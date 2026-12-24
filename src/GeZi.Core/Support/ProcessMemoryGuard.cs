using System;
using System.Runtime.InteropServices;

namespace GeZi.Core.Support
{
    /// <summary>
    /// P0 整机护栏的纯决策部分。目标不是平时省内存，而是避免 GeZi 把电脑逼进换页/OOM：
    /// 健康时完全放行（维持暴力并发），软压力只报警，硬压力自动暂歇，回落后带滞回恢复。
    /// 阈值按安装机器总内存自适应，不把某台开发机的绝对MB写死。
    /// </summary>
    public static class ProcessMemoryGuard
    {
        public enum Pressure { Healthy = 0, Soft = 1, Hard = 2 }

        public sealed class Sample
        {
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public long ProcessPrivate;
        }

        public static Pressure Evaluate(Sample s)
        {
            if (s == null || s.TotalPhysical == 0) return Pressure.Healthy;
            double total = s.TotalPhysical;
            double avail = s.AvailablePhysical;
            double priv = Math.Max(0, s.ProcessPrivate);
            // 硬压力：整机可用内存已很低，或本进程独占超过总内存 65% 且至少 1GiB。
            double hardAvail = Math.Max(256.0 * 1024 * 1024, total * 0.04);
            double hardPriv = Math.Max(1024.0 * 1024 * 1024, total * 0.65);
            if (avail < hardAvail || priv > hardPriv) return Pressure.Hard;
            // 软压力：给 UI/日志一个明确预警；不降低正常下载阈值。
            double softAvail = Math.Max(512.0 * 1024 * 1024, total * 0.10);
            double softPriv = Math.Max(768.0 * 1024 * 1024, total * 0.45);
            if (avail < softAvail || priv > softPriv) return Pressure.Soft;
            return Pressure.Healthy;
        }

        /// <summary>带滞回：自动暂歇后，必须降到 Healthy 才恢复，避免在软/硬边界抖动。</summary>
        public static bool NextHold(Pressure now, bool wasHeld)
        {
            if (!wasHeld) return now == Pressure.Hard;
            return now != Pressure.Healthy;
        }

        public static Sample Read()
        {
            var s = new Sample();
            try
            {
                MEMORYSTATUSEX m = new MEMORYSTATUSEX();
                m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref m))
                {
                    s.TotalPhysical = m.ullTotalPhys;
                    s.AvailablePhysical = m.ullAvailPhys;
                }
            }
            catch { }
            try { s.ProcessPrivate = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64; }
            catch { }
            return s;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }
}

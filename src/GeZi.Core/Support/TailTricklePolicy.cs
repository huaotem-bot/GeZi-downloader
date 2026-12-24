using System;

namespace GeZi.Core.Support
{
    /// <summary>
    /// P0 长尾：区分「收尾很快」和「最后少量字节长期低速涓流」。
    /// 旧看门狗只认6分钟零字节；19KB/s 的慢速正增长永远不算停滞。
    /// 本策略要求：剩余字节已进入尾部窗口，并连续观察满最短时间，期间平均有效推进速度低于下限。
    /// </summary>
    public static class TailTricklePolicy
    {
        public const long RemainingWindowBytes = 16L * 1024 * 1024;
        public const int MinElapsedSeconds = 30;
        public const double MinAverageBps = 128.0 * 1024;
        public const int MaxRefreshesPerRun = 2;

        public static bool IsTail(long totalBytes, long doneBytes)
        {
            if (totalBytes <= 0 || doneBytes < 0 || doneBytes >= totalBytes) return false;
            return totalBytes - doneBytes <= RemainingWindowBytes;
        }

        public static bool ShouldRescue(long totalBytes, long doneBytes, TimeSpan observed, long advancedBytes)
        {
            if (!IsTail(totalBytes, doneBytes)) return false;
            if (observed.TotalSeconds < MinElapsedSeconds) return false;
            if (advancedBytes <= 0) return false; // 零字节由原6分钟停滞看门狗处理
            double bps = advancedBytes / observed.TotalSeconds;
            return bps < MinAverageBps;
        }
    }
}

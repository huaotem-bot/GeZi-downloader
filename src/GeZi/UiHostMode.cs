// GeZi —— 多网盘下载器 (WPF/net48)

using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace GeZi
{
    /// <summary>隐藏的 UI 宿主：给「不靠人双击」的界面冒烟用。</summary>
    internal static class UiHostMode
    {
        private const string Switch = "--uihost";

        /// <summary>阶段日志：宿主卡住时靠它定位（默认写 %TEMP%\gezi-uihost.log）。</summary>
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "gezi-uihost.log");

        private static void Stage(string msg)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch
            {
                // 阶段日志写不进就放弃：它只用于排查宿主自己（写到 %TEMP%，正常不会失败）。
            }
            Console.Error.WriteLine("uihost: " + msg);
            Console.Error.Flush();
        }

        private static bool Requested(string[] args)
        {
            if (args == null) return false;
            foreach (string a in args)
                if (string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>跑冒烟场景。返回 false = 调用方应继续正常启动（本方法已处理完）。</summary>
        public static bool TryRun(Application app, string[] args)
        {
            if (!Requested(args)) return false;

            // 没有窗口时默认 ShutdownMode 会让进程立刻退出，必须显式控制。
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // ⚠️ App.xaml **故意没有 StartupUri**（单实例判重要在 OnStartup 里做），
            //    所以这里不需要、也不能去清它（赋 null 会抛 ArgumentNullException）。

            // ⚠️ 重载顺序：BeginInvoke(priority, delegate)。写成 BeginInvoke(delegate, priority)
            Stage("已请求，排队到 ApplicationIdle");
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 1;
                MainWindow win = null;
                Stage("回调开始");
                try
                {
                    win = new MainWindow();
                    Stage("MainWindow 构造完成");
                }
                catch (Exception ex)
                {
                    Stage("构造 MainWindow 失败: " + ex);
                    code = 2;
                }

                if (win != null)
                {
                    if (win.Content != null) code = 0;
                    Stage("Content=" + (win.Content != null ? "ok" : "null"));

                    // 2026-12-06：播放器卡的机械盘遮罩是纯显示层判断，
                    try
                    {
                        string veil = win._settingsPage.PlayerHddVeil == null
                            ? "missing"
                            : (win._settingsPage.PlayerHddVeil.Visibility == Visibility.Visible ? "visible" : "hidden");
                        string blur = win._settingsPage.PlayerCardContent != null && win._settingsPage.PlayerCardContent.Effect != null
                            ? "on" : "off";
                        string text = win._settingsPage.PlayerHddHint == null
                            ? "missing"
                            : (win._settingsPage.PlayerHddHint.Visibility == Visibility.Visible ? "visible" : "hidden");
                        Stage("PlayerHddMask=" + veil + " hint=" + text + " blur=" + blur);

                        // 打出实际颜色就能确认链路没断（none = 绑定失败）。
                        var thumbBrush = win._settingsPage.SpeedThumb != null ? win._settingsPage.SpeedThumb.Background as SolidColorBrush : null;
                        Stage("SpeedThumb=" + (thumbBrush != null ? thumbBrush.Color.ToString() : "none"));

                        // 2026-12-06：左下角小贴士 —— 确认它挂上去了、内容非空。
                        string tip = win.TipHost == null
                            ? "missing"
                            : (win.TipHost.Visibility == Visibility.Visible
                                ? "shown:" + (win.TipText != null ? win.TipText.Text : "")
                                : "hidden");
                        Stage("Tips=" + tip);
                    }
                    catch (Exception ex)
                    {
                        Stage("PlayerHddMask 检查失败: " + ex.GetType().Name);
                    }

                    try
                    {
                        // 泵几轮：启动期那些 async 初始化（策略快照、面板重建、日志定时器）都在这跑。
                        for (int i = 0; i < 3; i++)
                        {
                            PumpFor(400);
                            Stage("泵第 " + (i + 1) + " 轮完成");
                        }
                    }
                    catch (Exception ex)
                    {
                        Stage("泵消息循环失败: " + ex);
                        if (code == 0) code = 1;
                    }

                    try
                    {
                        TestFileSorting(win);
                        Stage("FileSorting=ok");
                    }
                    catch (Exception ex)
                    {
                        Stage("FileSorting=失败 " + ex.Message);
                        if (code == 0) code = 1;
                    }

                    // 2026-12-06：横向滚轮选择器是弹窗里动态创建的，不在主窗口树里。
                    // 这里单独建一个并 SetItems，确认构造 / 布局 / 定位不会抛异常。
                    try
                    {
                        var wp = new GeZi.Controls.HorizontalWheelPicker();
                        wp.SetItems(new[] { "16", "32", "64", "128", "256", "512", "1024", "2048" }, 5);
                        wp.Measure(new Size(380, 56));
                        wp.Arrange(new Rect(0, 0, 380, 56));
                        wp.UpdateLayout();
                        Stage("WheelPicker=建好 selected=" + wp.SelectedIndex);

                        // 选择音效直接走 winmm PlaySound：同步播一声，拿底层返回值。
                        // 这能区分「代码根本没调播放」与「调了但系统播不出声」。
                        try
                        {
                            int sndErr;
                            bool sndOk = GeZi.Controls.HorizontalWheelPicker.SelfTestSound(out sndErr);
                            Stage("TickSoundPlay=" + (sndOk ? "ok" : "fail err=" + sndErr));
                        }
                        catch (Exception ex)
                        {
                            Stage("TickSoundPlay=检查失败 " + ex.GetType().Name);
                        }
                    }
                    catch (Exception ex)
                    {
                        Stage("WheelPicker=失败 " + ex.GetType().Name + " " + ex.Message);
                    }

                    // 冒烟的目的是「构造 + 启动期初始化能不能跑通」，不是验证关闭路径
                    Stage("跳过 Close（未 Show 过的窗口上会卡死）");
                }

                Stage(code == 0 ? "UIHOST_OK" : "UIHOST_FAILED exit=" + code);
                Console.WriteLine(code == 0 ? "UIHOST_OK" : "UIHOST_FAILED exit=" + code);
                Console.Out.Flush();
                app.Shutdown(code);
            }));

            return true;
        }

        /// <summary>文件排序确定性自检（不联网、不弹窗）：失败抛异常。</summary>
        internal static void TestFileSorting(MainWindow win)
        {
            if (win == null) throw new ArgumentNullException(nameof(win));
            win.FileSortingSelfTest();
        }

        /// <summary>泵 毫秒的消息。</summary>
        private static void PumpFor(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Send)
            {
                Interval = TimeSpan.FromMilliseconds(ms),
            };
            timer.Tick += (s, e) =>
            {
                try { timer.Stop(); } catch { /* 计时器已停，停不掉不影响结束帧 */ }
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}

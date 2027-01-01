// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// MainWindow partial（拆分自 MainWindow.Download.cs）：链接选择弹窗、勾选下载与目录拉取

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // ToggleButton（续传列表的真复选框）
using System.Windows.Data;                  // Binding（同上）
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;   // RenderTargetBitmap（主题切换的双快照）
using System.Windows.Threading;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.DownloadEngine.Planning;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Services;
using System.Text.RegularExpressions;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using MessageBox = System.Windows.MessageBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Run = System.Windows.Documents.Run;
using TextTrimming = System.Windows.TextTrimming;
using DiagClock = System.Diagnostics.Stopwatch;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;
using ShapePath = System.Windows.Shapes.Path;   // 避免与 System.IO.Path 撞名

namespace GeZi
{
    public partial class MainWindow : Window
{
        /// <summary>内存日志队列上限（2026-12-04，针对「内存占用过高」）。</summary>
        private const int MaxQueuedLogLines = 20000;

        private void EnqueueLog(string msg, bool detail)
        {
            try
            {
                string text = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
                // 诊断级分片噪音只落盘。
                bool summaryLine = msg != null && msg.StartsWith("（同类", StringComparison.Ordinal);
                LogLevel level = summaryLine ? LogLevel.Trace : LogClassify.Of(msg, detail);
                bool trace = level == LogLevel.Trace;

                // 🚨🚨2026-12-05：先落盘再判队列；磁盘不可丢。
                FileLog.Write(level, text);

                if (_logQueue.Count >= MaxQueuedLogLines)
                {
                    // 只提示一次，免撑队列。
                    if (Interlocked.Exchange(ref _logQueueOverflowNotified, 1) == 0)
                    {
                        _logQueue.Enqueue(new LogLine
                        {
                            Text = DateTime.Now.ToString("HH:mm:ss") + "  [警告] 界面日志过多，已暂停显示新行"
                                + "（完整日志仍在 GeZi.log 与诊断包里）",
                            Detail = false,
                            Trace = false,
                        });
                    }
                    return;
                }

                _logQueue.Enqueue(new LogLine
                {
                    Text = text,
                    Detail = detail,
                    Trace = trace,
                });
            }
            catch
            {
                // FileLog.Write自兜底；此处吞入队异常，主流程无碍。
            }
        }

        /// <summary>进入「入队中」（**可终止**）。</summary>
        /// <returns>false = 本次点击**不应开始新的入队** —— 要么已在入队（本次点击已被当作 「终止」处理并触发了取消），要么按钮正被别的加载态占用（拒绝重入）。</returns>
        private bool BeginEnqueue(Button btn)
        {
            if (_enqueueCts != null)
            {
                // 入队中→再点=终止
                RequestCancelEnqueue();
                return false;
            }

            // 他态按钮→拒重入
            if (btn != null && _busyButtons.Contains(btn)) return false;

            _enqueueCts = new CancellationTokenSource();
            _enqueueBusyBtn = btn;
            if (btn != null)
                BeginBusy(btn, EnqueueBusyText, cancelable: true);
            return true;
        }

        /// <summary>请求终止当前「入队」流程。</summary>
        private void RequestCancelEnqueue()
        {
            try
            {
                LogDetail("正在终止入队…");
                _enqueueCts?.Cancel();
                // 立刻「正在终止…」并收回可点，免连点Cancel。
                if (_enqueueBusyBtn != null && _busyButtons.Contains(_enqueueBusyBtn))
                {
                    _enqueueBusyBtn.Content = UiBusy.BuildContent("正在终止…", _enqueueBusyBtn);
                    _enqueueBusyBtn.IsHitTestVisible = false;
                }
            }
            catch
            {
                // LogDetail不抛⇒_enqueueCts.Cancel必执行；EndEnqueueAsync还原文案。
            }
        }

        /// <summary>退出「入队中」态：清掉取消源并把按钮还原（保证至少显示 MinBusyMs）。</summary>
        private async Task EndEnqueueAsync(Button btn, long startedTicks)
        {
            try { _enqueueCts?.Dispose(); } catch { /* CancellationTokenSource.Dispose 失败只意味着内部计时器/等待句柄晚一点回收；下一行无条件清空 _enqueueCts，入队状态照常退出。 */ }
            _enqueueCts = null;
            _enqueueBusyBtn = null;
            await EndBusyAsync(btn, startedTicks);
        }

        // ---- 分享解析 ----

        /// <summary>「分享链接」输入框右侧的一键清空（×）。</summary>
        internal void OnClearLinkBox(object sender, RoutedEventArgs e)
        {
            try
            {
                _downloadPage.LinkBox.Clear();
                _downloadPage.LinkBox.Focus();   // 清空后把焦点还回去，方便直接粘贴下一条
            }
            catch
            {
                // 仅清输入框，失败可手删。
            }
        }

        /// <summary>用户常把夸克分享的**整段文案**粘进来，形如： 「我用夸克网盘给你分享了「xxx.pdf」，点击链接或复制整段内容，打开「夸克APP」即可获取。</summary>
        internal void OnLinkBoxPasting(object sender, DataObjectPastingEventArgs e)
        {
            try
            {
                if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText))
                    return;
                string text = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string;
                if (string.IsNullOrEmpty(text))
                    return;

                // 先原样抠URL（保fid/查询串），胜于按PwdId重建。
                var m = Regex.Match(text, @"https?://[^\s""'<>）】\]]+");
                string url = null;
                if (m.Success && m.Value.IndexOf("/s/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    url = m.Value;
                }
                else
                {
                    // 退路：按PwdId重建。
                    var info = ShareUrlParser.Parse(text);
                    if (!string.IsNullOrEmpty(info.PwdId))
                        url = "https://pan.quark.cn/s/" + info.PwdId;
                }

                if (string.IsNullOrEmpty(url))
                    return;   // 不是分享链接 → 原样粘贴，别动用户的东西

                // 覆盖粘贴内容
                e.DataObject = new DataObject(DataFormats.UnicodeText, url);

                // 文案带码则填上，便于排查。
                // 🚨2026-11-15：原仅夸克/UC的ShareUrlParser提码，
                string pastedPasscode = "";
                var info2 = ShareUrlParser.Parse(text);
                if (!string.IsNullOrEmpty(info2.Passcode))
                    pastedPasscode = info2.Passcode;
                else
                {
                    var panInfo = PanUrlParser.Parse(text);
                    if (panInfo != null && !string.IsNullOrEmpty(panInfo.Passcode))
                        pastedPasscode = panInfo.Passcode;
                }
                if (!string.IsNullOrEmpty(pastedPasscode) && string.IsNullOrEmpty(_downloadPage.PassBox.Text.Trim()))
                    _downloadPage.PassBox.Text = pastedPasscode;
            }
            catch { /* 粘贴绝不因为这里出错而失败 */ }
        }

        /// <summary>拆开迅雷内嵌登录返回的打包记录，把 refresh_token / sub / device_id / captcha_token 分别存进设置，只把 access_token 交给界面与登录流程。</summary>
        private string ConsumeXunleiRecord(string record)
        {
            string at, rt, sub, dev, cap;
            if (!XunleiProtocol.TryParseRecord(record, out at, out rt, out sub, out dev, out cap))
                return record;

            if (!string.IsNullOrEmpty(rt))
                _settings.XunleiWebRefreshToken = rt;
            if (!string.IsNullOrEmpty(sub))
                _settings.XunleiWebSub = sub;
            if (!string.IsNullOrEmpty(dev))
                _settings.XunleiWebDeviceId = dev;
            if (!string.IsNullOrEmpty(cap))
                _settings.XunleiCaptchaToken = cap;

            if (!string.IsNullOrEmpty(rt))
                LogDetail("[登录] 迅雷网页登录已取到 refresh_token，之后可自动续期，无需反复扫码。");
            else
                LogDetail("[登录] 迅雷网页登录未取到 refresh_token（网页可能尚未完成登录），到期后需重新扫码。");

            return at;
        }

        /// <summary>取一页目录（分享模式 / 网盘模式走各自接口）。</summary>
        private Task<QuarkClient.DirPage> FetchDirPageAsync(string fid, int page)
        {
            // 与分享家无关；须先于UsesProvider，否则UC分享后切网盘走错。
            if (!ShareMode)
                return OwnListDirPageAsync(fid, page);

            // 非夸克分享走IPanProvider；其ListShareAsync
            if (UsesProvider)
                return FetchOtherPanDirPageAsync(fid, page);

            return ShareClient.ShareDetailPageAsync(_share.PwdId, _share.Stoken, fid, page);
        }

        /// <summary>非夸克网盘的目录页：一次性取完，转成夸克的条目类型交给界面。</summary>
        private async Task<QuarkClient.DirPage> FetchOtherPanDirPageAsync(string fid, int page)
        {
            var one = new QuarkClient.DirPage();
            if (page > 1)
                return one;     // 已经把整份目录取回来了，没有第二页

            if (_share.Provider == null || _share.ShareRef == null)
                throw new InvalidOperationException("多网盘客户端未就绪。");

            var entries = await _share.Provider.ListShareAsync(_share.ShareRef, fid)
                .ConfigureAwait(false);

            // 字段搬运走PanEntryMapper（可自测）。
            one.Items.AddRange(PanEntryMapper.ToQuarkEntries(entries));
            one.HasMore = false;
            return one;
        }

        /// <summary>把下一批（DirRevealSize 条）放进列表；按当前排序同步已展示前缀，用增删差集保留对象与已选条目。</summary>
        private void RevealNextBatch()
        {
            if (_curDir == null) return;
            int target = ExtendTargetForSelected(Math.Min(_curDir.RevealCount + DirRevealSize, _curDir.Items.Count));
            var fresh = TrimFilesToPrefix(target);

            if (fresh.Count == 0)
            {
                _curDir.RevealCount = target;
                return;
            }

            var freshDirs = new List<ShareFileItem>();
            var pending = new List<KeyValuePair<ShareFileItem, int>>();
            int stagger = 0;

            // 2026-12-26（用户：「有时候中间会卡一下把一些内容折叠在一起然后再显示」）：
            // 原来每 Add 一项就 BeginInvoke 一次，容器生成时机不一致（有时 null 跳过、有时 IsVisible=false
            // 被设成 Opacity=0 等事件），导致部分行先隐身再一起冒出来。
            // 现在整批 Add 完，等 ItemContainerGenerator 生成完容器（ContainersGenerated）再统一播 StaggerIn。
            EventHandler onGenerated = null;
            onGenerated = (s, e) =>
            {
                try
                {
                    if (_downloadPage.FileList.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated) return;
                    _downloadPage.FileList.ItemContainerGenerator.StatusChanged -= onGenerated;
                    foreach (var kv in pending)
                    {
                        var container = _downloadPage.FileList.ItemContainerGenerator.ContainerFromItem(kv.Key) as FrameworkElement;
                        if (container != null) UiMotion.StaggerIn(container, kv.Value);
                    }
                }
                catch
                {
                    // 容器已回收/列表已重建：跳过动画即可
                }
            };
            _downloadPage.FileList.ItemContainerGenerator.StatusChanged += onGenerated;

            foreach (var it in fresh)
            {
                _files.Add(it);
                if (it.IsDir) freshDirs.Add(it);
                pending.Add(new KeyValuePair<ShareFileItem, int>(it, stagger++));
            }
            _curDir.RevealCount = target;

            // 只算刚露出的文件夹。
            QueueDirSizeScan(freshDirs);
        }

        /// <summary>递归求和：文件夹 = 所有子孙文件字节数之和。</summary>
        /// <param name="takeBudget">每发一次请求调一次；返回 false 表示预算耗尽，停止下钻。</param>
        /// <param name="ctx">本轮扫描的上下文快照。每进一层都比对一次：用户中途切网盘/退出分享时立刻停手， 绝不拿新客户端去请求旧 fid（那会报 file_not_found / guest missing pwd_id）。</param>
        private async Task<long> SumDirAsync(string fid, CancellationToken ct, Func<bool> takeBudget,
            DirSizeScanContext ctx = null)
        {
            if (string.IsNullOrEmpty(fid) || ct.IsCancellationRequested) return 0;
            if (ctx != null && !IsDirSizeContextCurrent(ctx)) return 0;

            long cached;
            if (_dirSizeCache.TryGetValue(DirSizeKey(fid), out cached)) return cached;
            if (!takeBudget()) return 0;

            // 非夸克盘：大小求和走provider。
            List<QuarkFileEntry> items;
            if (!ShareMode)
            {
                items = new List<QuarkFileEntry>(await OwnListDirAsync(fid).ConfigureAwait(true));
            }
            else if (UsesProvider)
            {
                var page = await FetchOtherPanDirPageAsync(fid, 1).ConfigureAwait(true);
                items = page.Items;
            }
            else
            {
                items = await ShareClient.ShareDetailAsync(_share.PwdId, _share.Stoken, fid);
            }

            long sum = 0;
            foreach (var it in items)
            {
                if (ct.IsCancellationRequested) return sum;
                if (ctx != null && !IsDirSizeContextCurrent(ctx)) return sum;
                if (it.IsDir)
                    sum += await SumDirAsync(it.Fid, ct, takeBudget, ctx);
                else
                    sum += it.Size;
            }
            // 上下文变则不写缓存，免记错账号。
            if (ctx == null || IsDirSizeContextCurrent(ctx))
                _dirSizeCache[DirSizeKey(fid)] = sum;
            return sum;
        }

        /// <summary>「免转存下载」：**不往自己网盘写中转文件**，直接从分享取链下载。</summary>
        /// <remarks>
        /// 用户要求：「右键解析后的文件应该会有免转存下载选项」。
        /// 原来这个能力是**隐式**的 —— 登录状态下默认走「转存→取直链」（更稳定，但会
        /// 往你网盘写一份、占用空间、还会留下中转垃圾），只有未登录或网盘容量不足时
        /// 才自动降级为免转存。现在给它一个显式入口。
        /// </remarks>
        private bool RequireDownloadAccess(string action)
        {
            if (_share.Provider != null && !_share.Provider.Capabilities.RequiresLogin) return true;
            return RequireLogin(action);
        }

        internal async void OnDownloadSelectedNoSave(object sender, RoutedEventArgs e)
        {
            if (!ShareMode)
            {
                Log("「免转下载」只在分享模式下可用（网盘文件无需转存）。");
                return;
            }
            if (!RequireDownloadAccess("下载")) return;
            long t0 = BusyClock();
            if (!BeginEnqueue(_downloadPage.DownloadSelBtn)) return;
            try
            {
                await StartDownloadAsync(
                    _downloadPage.FileList.SelectedItems.Cast<ShareFileItem>().ToList(), _enqueueCts.Token,
                    forceNoSave: true);
            }
            catch (OperationCanceledException)
            {
                Log("已终止入队（未加入任何下载任务）。");
            }
            finally
            {
                await EndEnqueueAsync(_downloadPage.DownloadSelBtn, t0);
            }
        }

        internal async void OnDownloadSelected(object sender, RoutedEventArgs e)
        {
            if (!RequireDownloadAccess("下载")) return;
            // 递归展开+取直链→「入队中…」；可点=终止。
            long t0 = BusyClock();
            if (!BeginEnqueue(_downloadPage.DownloadSelBtn)) return;
            try
            {
                await StartDownloadAsync(
                    _downloadPage.FileList.SelectedItems.Cast<ShareFileItem>().ToList(), _enqueueCts.Token);
            }
            catch (OperationCanceledException)
            {
                Log("已终止入队（未加入任何下载任务）。");
            }
            finally
            {
                await EndEnqueueAsync(_downloadPage.DownloadSelBtn, t0);
            }
        }

        internal async void OnDownloadAll(object sender, RoutedEventArgs e)
        {
            if (!RequireDownloadAccess("下载")) return;
            long t0 = BusyClock();
            if (!BeginEnqueue(_downloadPage.DownloadAllBtn)) return;
            try
            {
                await StartDownloadAsync(_files.ToList(), _enqueueCts.Token);
            }
            catch (OperationCanceledException)
            {
                Log("已终止入队（未加入任何下载任务）。");
            }
            finally
            {
                await EndEnqueueAsync(_downloadPage.DownloadAllBtn, t0);
            }
        }

        // ---- 获取直链（导出） ----

        /// <summary>「获取直链」—— 取到链接后弹出对话框，**上方**给出三种导出格式按钮： aria2c 命令 / curl 命令 / 纯直链；点任一个即按该格式导出（写文件 + 剪贴板）。</summary>
        internal async void OnFetchLinks(object sender, RoutedEventArgs e)
        {
            if (!RequireDownloadAccess("获取直链")) return;
            var selected = _downloadPage.FileList.SelectedItems.Cast<ShareFileItem>().ToList();
            if (selected.Count == 0)
            {
                Log("没有选中任何文件");
                return;
            }

            // 取直链每文件一次网络，数秒；还要弹窗。
            long t0 = BusyClock();
            if (!BeginBusy(_downloadPage.FetchLinksBtn, "获取中")) return;
            SetBusy(true);
            try
            {
                var files = await CollectFilesAsync(selected, "", 0);
                if (files.Count == 0) { Log("没有可获取链接的文件"); return; }
                // 不设文件数上限（2026-10-26）。

                LogDetail("共展开 " + files.Count + " 个文件，正在取直链…");
                var items = await FetchItemsChunkedAsync(files, CancellationToken.None);
                if (items == null || items.Count == 0) { Log("未取到任何直链"); return; }

                var withUrl = items.Where(it => !string.IsNullOrEmpty(it.Url)).ToList();
                // 2026-12-22（PR #60）：items 只含成功项，失败数必须用展开总数 files.Count 算。
                int noUrl = Math.Max(0, files.Count - withUrl.Count);
                if (withUrl.Count == 0)
                {
                    Log("全部条目都没有直链（分享可能已失效或限制游客下载）。");
                    return;
                }

                Log(string.Format("取到 {0} 条直链（{1} 条无链接）。", withUrl.Count, noUrl));

                // 先收加载态再弹窗。
                await EndBusyAsync(_downloadPage.FetchLinksBtn, t0);
                t0 = 0;
                ShowLinksDialog(withUrl, noUrl);
            }
            catch (Exception ex)
            {
                Log("获取直链失败：" + ex.Message);
            }
            finally
            {
                SetBusy(false);
                if (t0 != 0) await EndBusyAsync(_downloadPage.FetchLinksBtn, t0);
            }
        }

        /// <summary>直链导出对话框：**上方**文件管理器式页签（三种直链种类，只负责"选"）， **中间**待导出文件清单（只有文件名，不显示链接文本）， **下方**「导出直链 / 下载文件 / 关闭」。</summary>
        private void ShowLinksDialog(List<DownloadItem> items, int noUrlCount)
        {
            var win = new Window
            {
                Owner = this,
                Title = "获取直链",
            };
            // 统一弹窗外观。
            win.ResizeMode = ResizeMode.NoResize;
            DialogChrome.StyleWindow(win, 560, 460);
            // 2026-12-27：像「下载历史」一样用浅灰底 + 白卡片，文件行才浮得起来。
            DialogChrome.SetWindowSurface(win, "DialogBgBrush", "BorderBrushStrong");

            var root = DialogChrome.DialogRoot();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 标题
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 说明
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 页签 + 文件清单
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 底部按钮

            // 标题在自绘栏；「N 个文件」并入说明行首。

            // ===== 说明：页签选种类，导出靠按钮 =====
            var head = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                LineHeight = 19,
                Margin = new Thickness(0, 0, 0, 12),
            };
            // 与其它Hint同灰。
            var hintFg = TryFindResource("TextSecondaryBrush") as Brush;
            if (hintFg != null) head.Foreground = hintFg;
            // 2026-12-06：原红字「后三者自带UA/Cookie」，
            head.Inlines.Add(new Run(string.Format("共 {0} 个文件", items.Count)) { FontWeight = FontWeights.SemiBold });
            head.Inlines.Add(new Run(string.Format(" · 链接约 {0} 分钟内有效",
                GeZi.Core.Support.LinkLifetime.ServerSeconds / 60)));
            // 2026-12-06：勿ToolTip（曾横跨半屏）；一句说不清就不说。
            if (noUrlCount > 0)
                head.Inlines.Add(new Run(string.Format("（另有 {0} 条未取到链接，已略过）", noUrlCount)));
            Grid.SetRow(head, 1);
            root.Children.Add(head);

            // ===== 直链种类：分段+滑块 =====
            var segStyle = TryFindResource("SegmentedRadio") as Style;
            var tabPlain = new RadioButton
            {
                Content = "纯直链",
                Style = segStyle,
                GroupName = "LinkFormat",
                IsChecked = true,
                Margin = new Thickness(0),
            };
            var tabCurl = new RadioButton
            {
                Content = "curl 命令",
                Style = segStyle,
                GroupName = "LinkFormat",
                Margin = new Thickness(2, 0, 0, 0),
            };
            var tabAria = new RadioButton
            {
                Content = "aria2c 命令",
                Style = segStyle,
                GroupName = "LinkFormat",
                Margin = new Thickness(2, 0, 0, 0),
            };
            var tabMotrix = new RadioButton
            {
                Content = "Motrix 界面",
                Style = segStyle,
                GroupName = "LinkFormat",
                Margin = new Thickness(2, 0, 0, 0),
            };
            // 「后两者自带UA与Cookie」。
            var tabBar = new StackPanel { Orientation = Orientation.Horizontal };
            var segGrid = new Grid();
            SegmentedSlider.SetIsEnabled(segGrid, true);
            var segThumb = new Border
            {
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                Background = TryFindResource("SurfaceBrush") as Brush,
            };
            SegmentedSlider.SetThumb(segGrid, segThumb);
            segGrid.Children.Add(segThumb);
            segGrid.Children.Add(tabBar);

            var segHost = new Border
            {
                Child = segGrid,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(8),
                Background = TryFindResource("SurfaceSunkenBrush") as Brush,
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 12),
            };

            tabBar.Children.Add(tabPlain);
            tabBar.Children.Add(tabCurl);
            tabBar.Children.Add(tabAria);
            tabBar.Children.Add(tabMotrix);

            // 互斥，默认「纯直链」。
            LinkExporter.Format chosen = LinkExporter.Format.PlainUrls;
            Action syncTabs = () =>
            {
                tabPlain.IsChecked = chosen == LinkExporter.Format.PlainUrls;
                tabCurl.IsChecked = chosen == LinkExporter.Format.Curl;
                tabAria.IsChecked = chosen == LinkExporter.Format.Aria2;
                tabMotrix.IsChecked = chosen == LinkExporter.Format.MotrixGui;
            };

            // 2026-12-27：页签切换是纯本地状态，直接切——不再闪「正在切换到…」假忙态。
            tabPlain.Click += (s, e) => { chosen = LinkExporter.Format.PlainUrls; syncTabs(); };
            tabCurl.Click += (s, e) => { chosen = LinkExporter.Format.Curl; syncTabs(); };
            tabAria.Click += (s, e) => { chosen = LinkExporter.Format.Aria2; syncTabs(); };
            tabMotrix.Click += (s, e) => { chosen = LinkExporter.Format.MotrixGui; syncTabs(); };
            syncTabs();

            // 2026-12-27：像「下载历史」一样用白卡片行（文件类型图标 + 文件名 + 大小），不再是一行纯文本。
            var list = DialogChrome.StyledList();
            list.FontSize = 12;
            list.Padding = new Thickness(0);
            list.SelectionMode = SelectionMode.Single;
            list.IsSynchronizedWithCurrentItem = false;
            list.ItemContainerStyle = BuildHistoryRowStyle(false, false);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            // 列表封顶，配合 FitToContent 让 1 个文件时窗口不留大片空白。
            list.MaxHeight = 280;
            foreach (var it in items)
                list.Items.Add(BuildLinkRow(it));
            // 上为种类控件，下为文件卡。
            var contentArea = new Grid();
            contentArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid.SetRow(segHost, 0);
            contentArea.Children.Add(segHost);

            Grid.SetRow(list, 1);
            contentArea.Children.Add(list);

            Grid.SetRow(contentArea, 2);
            root.Children.Add(contentArea);

            // ===== 底部按钮等宽 =====
            var copyAll = DialogChrome.PrimaryButton("导出直链");
            var dlBtn = DialogChrome.SecondaryButton("下载文件");
            var close = DialogChrome.SecondaryButton("关闭");
            copyAll.MinWidth = 126;
            dlBtn.MinWidth = 126;
            close.MinWidth = 90;
            // 2026-12-06：同续传弹窗。
            var btns = new Grid();
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(dlBtn, 0);
            btns.Children.Add(dlBtn);

            close.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(close, 2);
            btns.Children.Add(close);

            Grid.SetColumn(copyAll, 3);
            btns.Children.Add(copyAll);

            var footer = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            var footerDivider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 14) };
            footerDivider.SetResourceReference(Border.BackgroundProperty, "BorderBrushSoft");
            footer.Children.Add(footerDivider);
            footer.Children.Add(btns);
            Grid.SetRow(footer, 3);
            root.Children.Add(footer);

            win.Content = root;

            // 2026-12-27：窗口高度按内容取高（1 个文件就是一个小弹窗，不留底部空白）。
            DialogChrome.FitToContent(win, root, 560);

            // 导出仅此处读页签。
            copyAll.Click += (s, e) => ExportLinksFromDialog(win, items, chosen);
            dlBtn.Click += async (s, e) =>
            {
                win.Close();
                // 复用已取链接。
                await StartDownloadFromItems(items);
            };
            close.Click += (s, e) => win.Close();

            win.ShowDialog();
        }

        /// <summary>「获取直链」列表的一行：文件类型图标 + 文件名 + 大小（与下载历史同款卡片）。</summary>
        private Border BuildLinkRow(DownloadItem it)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var glyph = new System.Windows.Shapes.Path
            {
                Data = FileTypeIconConverter.GeometryFor(it.Name),
                Stretch = Stretch.Uniform,
                Width = 17,
                Height = 17,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
                FileTypeIconConverter.BrushKeyFor(it.Name));
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var nameText = new TextBlock
            {
                Text = string.IsNullOrEmpty(it.Name) ? "(未命名)" : it.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            stack.Children.Add(nameText);

            var subParts = new List<string>();
            if (!string.IsNullOrEmpty(it.RelDir)) subParts.Add(it.RelDir);
            if (it.Size > 0) subParts.Add(Util.FormatSize(it.Size));
            if (subParts.Count > 0)
            {
                var subText = new TextBlock
                {
                    Text = string.Join("  ·  ", subParts),
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                subText.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                stack.Children.Add(subText);
            }

            Grid.SetColumn(stack, 1);
            grid.Children.Add(stack);

            return new Border
            {
                Child = grid,
                Padding = new Thickness(16, 10, 16, 11),
                Background = Brushes.Transparent,
            };
        }

        /// <summary>在「获取直链」对话框里按选定格式导出（**只写桌面文件**）。</summary>
        private void ExportLinksFromDialog(Window owner, List<DownloadItem> items,
            LinkExporter.Format format)
        {
            if (!IsLoggedInAny && _share.Provider == null) { NoticeNeedLogin("导出直链需要先登录或解析分享，已切到登录页"); return; }

            var list = new List<LinkExporter.Item>();
            int skipped = 0;
            foreach (var it in items)
            {
                if (string.IsNullOrEmpty(it.Url)) { skipped++; continue; }
                string rel = string.IsNullOrEmpty(it.RelDir)
                    ? it.Name
                    : Path.Combine(it.RelDir, it.Name);
                list.Add(new LinkExporter.Item { Url = it.Url, OutputPath = rel });
            }

            // 🚨2026-12-08：_share.Client仅夸克/UC有⇒阿里/迅雷导出时null，UI线程NullReferenceException（取153条后崩）。
            PanKind exportKind = ShareMode ? _share.Kind : _panAccount.ActiveKind;
            var exportProfile = GeZi.Core.Support.PanClientProfile.For(exportKind);
            string exportUa = exportProfile.DownloadUserAgent;
            string exportReferer = exportProfile.Referer;
            var shareQuark = _share.Client;
            string exportCookie = shareQuark != null ? (shareQuark.CookieStr ?? "") : "";

            string text = LinkExporter.Build(list, exportUa,
                exportCookie, exportReferer, format,
                // 须绝对路径（Motrix独立进程）。
                absoluteSaveDir: EffectiveOutDir());
            if (string.IsNullOrEmpty(text))
            {
                Log("没有可导出的直链");
                return;
            }

            // 2026-12-27：像「导出 Cookie」一样让用户自己选保存位置，不再直接写桌面。
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出直链",
                Filter = "文本文件|*.txt",
                FileName = "GeZi-直链导出-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            };
            if (dlg.ShowDialog(owner) != true)
                return;

            string outFile = dlg.FileName;
            try
            {
                File.WriteAllText(outFile, text, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log("写导出文件失败：" + ex.Message);
                AppDialog.Show(owner, "导出失败：" + ex.Message + "\n\n目标位置：" + outFile,
                    "导出直链", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Log(string.Format("已导出 {0} 条直链（格式：{1}），跳过 {2} 条无链接项。",
                list.Count, format, skipped));
            if (outFile != null)
                Log("导出文件：" + outFile);
            Log("注意：直链有时效，请尽快使用。");

            AppDialog.Show(owner,
                string.Format("已导出 {0} 条直链（{1}）。\n\n文件：\n{2}\n\n" +
                    "注意：直链带签名有时效，请尽快交给下载器使用。",
                    list.Count, FormatName(format),
                    outFile ?? "（写入失败）"),
                "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>按**文件大小比例**把总连接预算分给这一批任务，返回与入参等长的线程数数组。</summary>
        /// <param name="kind">这一批任务来自哪家网盘。</param>
        /// <remarks>
        /// 🚨🚨 2026-11-07 修「设置了各网盘线程却完全没生效（只有调低有效）」。
        /// <para>
        /// 旧实现这里是 <c>Math.Min(_settings.Threads, MaxRealConcurrency)</c> —— 只读**全局**
        /// <c>_settings.Threads</c>，一个字都没读 per-pan 配置。而 per-pan 值只在调度器里
        /// 被当作 <c>MaxParallelCount</c>（上限）夹一次：
        /// </para>
        /// <code>
        /// DownloadScheduler: int want = job.Threads &gt; 0 ? job.Threads : DownloadThreads;
        ///                    if (job.MaxParallelCount &gt; 0 &amp;&amp; want &gt; job.MaxParallelCount) want = job.MaxParallelCount;
        /// </code>
        /// <para>
        /// ⇒ per-pan 值**只能往下压、永远不能往上抬**。迅雷设 16 有效（256 被压下来）、
        /// 阿里设 64 有效，但夸克设 512 **完全无效** —— 基数早就被锁成 256，而 512 这个上限
        /// 比 256 大，夹了个寂寞。用户看到的就是「怎么改都只像作用于全局」。
        /// </para>
        /// <para>
        /// 现在基数直接取 <see cref="ThreadsFor"/>(kind)：per-pan 覆盖值优先、否则走
        /// <see cref="DefaultThreadsFor"/>（全局 <c>Threads</c> 回落基准），最后叠服务端硬上限。
        /// 这样调高调低都真正生效，而迅雷 16 / 阿里 64 / UC 256 这些实测阈值仍然保留。
        /// </para>
        /// </remarks>
        private int[] AllocateThreads(IList<long> sizes, PanKind kind)
        {
            return AllocateThreads(sizes, kind, 0);
        }

        /// <summary>同上，但可以指定这一桶能用的**连接预算**（只给混合网盘分桶用）。</summary>
        /// <param name="budget">0 = 用全局 （512）—— 单网盘批走这条，行为与改造前逐字一致。</param>
        private int[] AllocateThreads(IList<long> sizes, PanKind kind, int budget)
        {
            int cap = ThreadsFor(kind);
            // 分桶预算小于上限时，单文件不超预算。
            if (budget > 0 && budget < cap) cap = budget;
            return GeZi.DownloadEngine.ThreadAllocator.Allocate(
                sizes,
                cap,
                budget > 0 ? budget : DownloadConnBudget,
                MinThreadsPerFile,
                // 并发上限约束同时量级。
                EffectiveConcurrentTasks());
        }

        /// <summary>给**混合网盘**的一批任务分配线程数（只给续传用，新建任务时整批同源）。</summary>
        /// <remarks>
        /// <para>
        /// <see cref="ThreadAllocator.Allocate"/> 的 <c>perFileCap</c> 是**单值**参数，
        /// 而「继续下载」一批里可能同时有夸克、UC、阿里、迅雷的记录。
        /// 整批用一个 cap 必然错：按夸克算会撑爆迅雷（503 洪泛），
        /// 按迅雷算会把夸克饿到 16 路。
        /// </para>
        /// <para>
        /// ⇒ 按网盘**分桶**各算一次 <c>Allocate</c>，再按原始下标合并回去。
        /// 每家的份额仍在自己的桶内按大小比例分，语义与单网盘批次完全一致。
        /// </para>
        /// </remarks>
        private int[] AllocateThreadsByPan(IList<long> sizes, IList<PanKind> kinds)
        {
            int n = sizes == null ? 0 : sizes.Count;
            var result = new int[n];
            if (n == 0) return result;
            if (kinds == null || kinds.Count < n)
            {
                // 来源未知按夸克不限。
                return AllocateThreads(sizes, PanKind.Quark);
            }

            // 按网盘分桶。
            var buckets = new Dictionary<PanKind, List<int>>();
            for (int i = 0; i < n; i++)
            {
                PanKind k = kinds[i];
                List<int> idx;
                if (!buckets.TryGetValue(k, out idx))
                {
                    idx = new List<int>();
                    buckets[k] = idx;
                }
                idx.Add(i);
            }

            foreach (var kv in buckets)
            {
                var sub = new List<long>(kv.Value.Count);
                foreach (int i in kv.Value) sub.Add(sizes[i]);
                // 🚨每桶各用己预算。
                int bucketBudget = DownloadSizing.PanBucketBudget(
                    DownloadConnBudget, kv.Value.Count, n, MinThreadsPerFile);
                var subAlloc = AllocateThreads(sub, kv.Key, bucketBudget);
                for (int j = 0; j < kv.Value.Count && j < subAlloc.Length; j++)
                    result[kv.Value[j]] = subAlloc[j];
            }
            return result;
        }

        /// <summary>真正可用的下载根目录。</summary>
        internal string EffectiveOutDir()
        {
            string dir = (_settings.OutDir ?? "").Trim();
            if (dir.Length > 0) return dir;
            return Path.Combine(Util.GetDownloadsFolder(), "鸽子下载");
        }

        /// <summary>网盘容量不足的事前提示（T37，2026-12-04）。</summary>
        private void NoticePanCapacityShortfall(PanKind kind, List<ShareFileItem> files)
        {
            long total = PanTotalOf(kind);
            long used = PanUsedOf(kind);
            if (total <= 0 || used < 0) return;

            long free = total - used;
            if (free <= 0) return;

            long need = 0;
            foreach (var f in files)
            {
                if (f != null && f.Size > 0) need += f.Size;
            }
            if (need <= 0 || need <= free) return;

            Log("网盘剩余空间可能不足：需要 " + Util.FormatSize(need)
                + "，剩余 " + Util.FormatSize(free) + "；转存失败时会自动改用「免转存」路径。");
            ShowIslandNotice("网盘空间可能不足，必要时自动走免转存");
        }
    }
}

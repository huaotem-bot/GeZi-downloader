// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// MainWindow partial（拆分自 MainWindow.Browse.cs）：目录浏览、文件列表、面包屑与云端删除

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
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.DownloadEngine.Storage;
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
        // ---- 自有网盘访问层（当前账号） ----

        /// <summary>列当前账号网盘的某个目录（全部条目，不分页）。</summary>
        private async Task<IReadOnlyList<QuarkFileEntry>> OwnListDirAsync(string fid)
        {
            if (OwnIsQuarkLike)
                return await _panAccount.Client.ListDirAsync(fid).ConfigureAwait(true);

            if (_panAccount.OwnProvider == null)
                throw new InvalidOperationException(ActivePanDisplayName + " 客户端未就绪，请重新登录。");
            // 2026-12-22：界面根目录传 "0"（夸克/UC 口径）；新四家根目录 id 各不相同
            // （阿里 root / 迅雷空串 / 139 root / 115网盘 d0 / 天翼 -11 / PikPak 空串），先归一化。
            string pFid = fid;
            if (string.IsNullOrEmpty(pFid) || pFid == "0")
                pFid = RootShareFidOf(_panAccount.ActiveKind, null);
            return await _panAccount.OwnProvider.ListOwnDirAsync(pFid).ConfigureAwait(true);
        }

        /// <summary>列当前账号网盘目录的**一页**。</summary>
        private async Task<QuarkClient.DirPage> OwnListDirPageAsync(string fid, int page)
        {
            if (OwnIsQuarkLike)
            {
                // 2026-11-01修「切网盘卡加载」：
                var c = _panAccount.Client;
                if (c == null)
                {
                    LogDetail("目录加载被跳过：当前没有可用的网盘客户端（可能正在切换网盘）。");
                    return new QuarkClient.DirPage();
                }
                return await c.ListDirPageAsync(fid, page).ConfigureAwait(true);
            }

            var one = new QuarkClient.DirPage();
            if (page > 1)
                return one;
            var entries = await OwnListDirAsync(fid).ConfigureAwait(true);
            if (entries != null)
                one.Items.AddRange(entries);
            one.HasMore = false;
            return one;
        }

        // ---- 模式切换 ----

        internal async void OnModeChanged(object sender, RoutedEventArgs e)
        {
            if (_downloadPage.SharePanel == null)
                return;

            bool nowShare = ShareMode;

            // 2026-12-05修「未载完切回解析页，串页」：
            _dirLoadToken++;

            // ⚠️原拦截弹窗已删

            _downloadPage.SharePanel.Visibility = nowShare ? Visibility.Visible : Visibility.Collapsed;
            // 四家切换条仅「我的网盘」；分享链接自带类型。
            if (_downloadPage.DrivePanTabsHost != null)
                _downloadPage.DrivePanTabsHost.Visibility = nowShare ? Visibility.Collapsed : Visibility.Visible;
            if (!nowShare)
                RefreshDrivePanTabs();

            // ① 存离开模式导航态
            CaptureNav(nowShare ? _driveNav : _shareNav);

            // ② 恢复进入模式旧态。
            var snap = nowShare ? _shareNav : _driveNav;
            if (snap.Files.Count > 0)
            {
                ApplyNav(snap);
                LogDetail("已切回上次的目录" + (snap.PathList.Count > 0
                        ? "：" + string.Join(" / ", snap.PathList)
                        : "（根目录）"));
                return;
            }

            // ③ 无快照才走原流程
            ResetNav();
            if (!nowShare)
            {
                if (!IsLoggedInAny)
                {
                    // 2026-11-14：原仅记日志
                    RequireLogin("浏览我的网盘");
                    return;
                }
                await LoadDirAsync("0");
            }
        }

        /// <summary>把当前导航状态存进指定快照。</summary>
        private void CaptureNav(NavSnapshot into)
        {
            if (into == null) return;
            into.Files = _files.ToList();
            into.CurFid = _curFid;
            into.FidStack = _fidStack.ToList();   // Stack.ToList() = 栈顶在前（pop 顺序）
            into.PathList = _pathList.ToList();
            into.PwdId = _share.PwdId;
            into.Stoken = _share.Stoken;
            into.StartFid = _share.StartFid;
        }

        /// <summary>把快照还原成当前导航状态（含分享的 pwd_id / stoken）。</summary>
        private void ApplyNav(NavSnapshot s)
        {
            if (s == null) return;

            // 🚨2026-11-07单向卡顿：
            var boundSrc = _downloadPage.FileList != null ? _downloadPage.FileList.ItemsSource : null;
            try { if (_downloadPage.FileList != null) _downloadPage.FileList.ItemsSource = null; } catch { /* 解绑 ItemsSource 只是为了一次性填满减少重排；失败时仍在原绑定上逐条 Add，只是退回旧的慢路径，快照内容一条不少。 */ }

            _files.Clear();
            foreach (var f in s.Files) _files.Add(f);

            try { if (_downloadPage.FileList != null) _downloadPage.FileList.ItemsSource = boundSrc ?? _files; } catch { /* ItemsSource 赋值只是换引用、不会因集合内容抛；万一失败，_files 数据完好，下一次 ApplyNav 会用 _files 重新绑定。 */ }

            _curFid = s.CurFid ?? "0";

            _fidStack.Clear();
            // Stack.ToList()栈顶在前。
            for (int i = s.FidStack.Count - 1; i >= 0; i--)
                _fidStack.Push(s.FidStack[i]);

            _pathList.Clear();
            _pathList.AddRange(s.PathList);

            _share.PwdId = s.PwdId;
            _share.Stoken = s.Stoken;
            _share.StartFid = string.IsNullOrEmpty(s.StartFid) ? "0" : s.StartFid;

            // 🚨2026-10-25「网盘显分享文件」：
            _curDir = new DirCacheEntry
            {
                Items = new List<ShareFileItem>(s.Files),
                RevealCount = s.Files.Count,
                HasMore = false,
                NextPage = 2
            };
            SortDirItems(_curDir.Items);
            // 旧目录大小计算作废。
            ResetDirSizeScan();
            UpdateDirMoreHint();

            UpdatePathText();
            UpdateEmptyStates();
        }

        private void ResetNav()
        {
            _files.Clear();
            _fidStack.Clear();
            _pathList.Clear();
            _curFid = "0";
            UpdatePathText();
        }

        /// <summary>「解析」是否正在跑。</summary>
        private bool _parseInFlight;

        internal async void OnParseClick(object sender, RoutedEventArgs e)
        {
            if (_parseInFlight)
            {
                Log("正在解析，请稍候…");
                return;
            }

            _parseInFlight = true;
            try
            {
                await ParseShareCoreAsync().ConfigureAwait(true);
            }
            finally
            {
                _parseInFlight = false;
            }
        }

        /// <summary>解析分享的实际流程（闸门已在 里）。</summary>
        /// <param name="alreadyBusy">调用方已经把这个按钮切成忙态时传 true（口令解析那条路会先 busy 再回头调这里）， 这样按钮不会因为"重复 BeginBusy"被拒而白跑一次。</param>
        private async Task ParseShareCoreAsync(bool alreadyBusy = false)
        {
            string url = _downloadPage.LinkBox.Text.Trim();
            if (string.IsNullOrEmpty(url))
            {
                Log("请先粘贴分享链接");
                NoticeParse("请输入分享链接或口令");
                return;
            }

            // 2026-12-26（issue #17）：百度网盘不支持，给明确提示而不是「请输入分享链接或口令」。
            if (PanUrlParser.IsUnsupportedPanLink(url))
            {
                Log("暂不支持百度网盘分享链接：" + url);
                NoticeParse("暂不支持百度网盘，目前支持：夸克 / UC / 阿里 / 迅雷 / 移动 / 115网盘 / 天翼 / PikPak");
                return;
            }

            // 解析分享须分享链接模式；我的网盘下会列自己网盘。
            if (_downloadPage.ShareModeRadio != null && _downloadPage.ShareModeRadio.IsChecked != true)
                _downloadPage.ShareModeRadio.IsChecked = true;

            // 🚨UC跟夸克同链路；其余六家协议独立，走 provider 解析。
            var otherPan = PanUrlParser.Parse(url);
            if (otherPan != null && LinkRoutePolicy.IsProviderKind(otherPan.Kind))
            {
                await ParseOtherPanAsync(otherPan, alreadyBusy).ConfigureAwait(true);
                return;
            }

            // UC走夸克链路，仅换Cookie/域。
            var parseKind = otherPan != null ? otherPan.Kind : PanKind.Quark;
            _share.Kind = parseKind;
            _share.ShareRef = null;
            if (_share.Provider != null)
            {
                try { _share.Provider.Dispose(); } catch { /* 换分享前释放旧的 _share.Provider；Dispose 失败不影响随后置 null 和新分享解析，旧 provider 不再被引用。 */ }
                _share.Provider = null;
            }

            var info = ShareUrlParser.Parse(url);
            if (info.IsKouling)
            {
                // 口令 /~469d3M9zTu~:/、~U_C…~ 非链接，可解析。
                Log("识别到口令（" + info.Kouling + "），正在换成分享链接…");
                await ParseShareCommandAsync(url).ConfigureAwait(true);
                return;
            }
            if (string.IsNullOrEmpty(info.PwdId))
            {
                // 非四家链接，无/s/xxx ID。
                Log("没能从输入里认出分享 ID，按口令处理。");
                await ParseShareCommandAsync(url).ConfigureAwait(true);
                return;
            }
            string passcode = string.IsNullOrEmpty(_downloadPage.PassBox.Text.Trim()) ? info.Passcode : _downloadPage.PassBox.Text.Trim();
            // 文案含提取码则回填，便于判断失败。
            if (!string.IsNullOrEmpty(info.Passcode) && _downloadPage.PassBox.Text.Trim() != info.Passcode)
                _downloadPage.PassBox.Text = info.Passcode;
            _share.PwdId = info.PwdId;
            // 🚨2026-11-03记原始链接。
            _share.ShareUrl = _downloadPage.LinkBox != null ? _downloadPage.LinkBox.Text.Trim() : null;
            // 提取码留副本：回调不能读PassBox，重解析须用。
            _share.Passcode = passcode;
            _linkCache.Clear();   // 换分享后旧 fid 的直链不再适用
            // 目录/大小缓存：fid仅分享内有效。
            _dirCache.Clear();
            _dirSizeCache.Clear();

            // ⚠️绝勿动_panAccount.Client；解析夸克分享会顶掉迅雷账号。
            if (_share.Client != null)
            {
                try { _share.Client.Dispose(); } catch { /* _share.Client 马上被替换或重建；Dispose 失败只会留下无引用客户端，不影响当前 _panAccount.Client（登录账号）。 */ }
                _share.Client = null;
            }
            if (_panAccount.Client == null || _panAccount.Client.Kind != parseKind)
            {
                // 非本家则单建本家客户端；UC用UcCookie、夸克用Cookie，勿混；2026-12-26 账号库优先。
                string shareCookie = PanCredentialFor(parseKind);
                _share.Client = new QuarkClient(shareCookie, parseKind);
            }

            // 解析两次请求，须显忙态。
            long t0 = BusyClock();
            // ⚠️alreadyBusy勿再BeginBusy。
            bool ownsBusy = !alreadyBusy;
            if (ownsBusy && !BeginBusy(_downloadPage.ParseBtn, "解析中")) return;
            SetBusy(true);
            try
            {
                _share.Stoken = await ShareClient.GetStokenAsync(info.PwdId, passcode);
                if (string.IsNullOrEmpty(_share.Stoken))
                {
                    Log("获取分享凭证失败（可能需登录或提取码错误）");
                    // 解析失败统一此句，免分不清链接/码/登录。
                    NoticeParse("链接已失效或网络故障");
                    NoticeNeedLogin("获取分享凭证失败，可能需要登录或提取码不对", false);
                    NotifyIfHidden("自动解析失败",
                        "获取分享凭证失败，可能需要登录，或分享提取码不正确。");
                    return;
                }
                ResetNav();
                _curFid = info.StartFid;
                _share.StartFid = string.IsNullOrEmpty(info.StartFid) ? "0" : info.StartFid;
                await LoadDirAsync(_curFid);
                Log("解析成功。双击文件夹进入子目录；选中文件后点「下载选中」即可下载"
                    + "（多选用 Shift / Ctrl+点击，或右键该行）。");
                // 记解析历史（保留双击）。
                RecordShareHistory(info.PwdId, passcode, info.StartFid);
                // 收藏进入→自动定位该文件。
                TryDrillToFavoriteTarget();
                if (_files.Count == 0)
                {
                    // 空目录提示须分真空/链接失效。
                    NoticeParse("链接已失效或网络故障");
                }
                else
                {
                    NoticeParse("解析成功，共 " + _files.Count + " 个文件");
                }
                NotifyIfHidden("已解析剪贴板里的分享链接",
                    _files.Count > 0
                        ? "共 " + _files.Count + " 个文件。双击托盘图标打开窗口即可下载。"
                        : "该分享的当前目录是空的（文件可能在子目录里）。双击托盘图标打开窗口查看。");
            }
            catch (PasscodeRequiredException pex)
            {
                // 需提取码属正常，直聚焦码框。
                string title = string.IsNullOrEmpty(pex.ShareTitle) ? "" : "：" + pex.ShareTitle;
                Log("该分享需要提取码" + title + "，请在提取码框填写后重试");
                NoticeParse("该分享需要提取码，请在提取码框填写后重试");
                if (_downloadPage.PassBox != null)
                {
                    try { _downloadPage.PassBox.Focus(); } catch { /* 提取码框已经加载出来，Focus 只影响光标位置；聚焦失败时用户点一下输入框即可，需要提取码的业务分支已正常提示。 */ }
                }
            }
            catch (Exception ex)
            {
                Log("解析失败: " + ex.Message);
                NoticeParse("链接已失效或网络故障");
                NotifyIfHidden("自动解析失败", ex.Message);
            }
            finally
            {
                SetBusy(false);
                // 仅还原自开忙态；alreadyBusy归外层EndBusyAsync。
                if (ownsBusy)
                    await EndBusyAsync(_downloadPage.ParseBtn, t0);
            }
        }

        /// <summary>解析 provider 通道网盘（阿里/迅雷/移动/115网盘/天翼/PikPak）的分享。</summary>
        /// <param name="alreadyBusy">调用方已经把这个按钮切成忙态时传 true（口令解析那条路会先 busy 再回头调这里）， 否则 会因"已在忙 → 拒绝重入"直接返回，等于什么都没干。</param>
        private async Task ParseOtherPanAsync(PanShareRef shareRef, bool alreadyBusy = false)
        {
            string panName = PanUrlParser.DisplayNameOf(shareRef.Kind);

            // ① 取凭证建客户端（阿里/迅雷走 CreateProviderFor；新四家凭证在 Settings 新字段）
            IPanProvider provider;
            try
            {
                provider = (shareRef.Kind == PanKind.Aliyun || shareRef.Kind == PanKind.Xunlei)
                    ? CreateProviderFor(shareRef.Kind)
                    : CreateExtendedPanProvider(shareRef.Kind);
            }
            catch (Exception ex)
            {
                Log(panName + "客户端创建失败: " + ex.Message);
                return;
            }

            // 115网盘游客可免转存解析；其余 provider 仍要求登录。
            bool guestAllowed = provider != null && !provider.Capabilities.RequiresLogin;
            if (provider == null || (!provider.IsLoggedIn && !guestAllowed))
            {
                // 短期access_token已登录。
                if (shareRef.Kind == PanKind.Aliyun)
                {
                    provider?.Dispose();
                    TryAutoRenewAliyunCredential("解析时缺少可用令牌");
                    Log("阿里云盘令牌已过期，正在后台自动续期；完成后请再点一次「解析」。");
                    return;
                }

                string hint = PanProviderRegistry.CredentialHint(shareRef.Kind);
                Log(panName + "尚未配置登录凭证（需要：" + hint + "）。");
                NoticeNeedLogin("还没登录" + panName + "，已切到登录页");
                provider?.Dispose();
                return;
            }

            // ② 切多网盘态，清旧缓存。
            _share.Provider?.Dispose();
            _share.Provider = provider;
            _share.Kind = shareRef.Kind;
            _share.ShareRef = shareRef;

            // 🚨2026-11-15只认链接内提取码，
            string typedPasscode = (_downloadPage.PassBox != null ? _downloadPage.PassBox.Text : "").Trim();
            if (!string.IsNullOrEmpty(typedPasscode))
                shareRef.Passcode = typedPasscode;
            else if (!string.IsNullOrEmpty(shareRef.Passcode) && _downloadPage.PassBox != null)
                _downloadPage.PassBox.Text = shareRef.Passcode;   // 链接里带码就回填到框里，让用户看得见

            _share.Passcode = shareRef.Passcode ?? "";

            // 2026-11-02：分享ID写_share.PwdId。
            _share.PwdId = shareRef.ShareId ?? "";
            // 🚨2026-11-03：记原始链接。
            _share.ShareUrl = _downloadPage.LinkBox != null ? _downloadPage.LinkBox.Text.Trim() : null;
            _share.Stoken = "";   // 阿里/迅雷不走 stoken 那套（provider 内部自己处理）
            _linkCache.Clear();
            _dirCache.Clear();
            _dirSizeCache.Clear();

            long t0 = BusyClock();
            // ⚠️口令路径已忙；再BeginBusy被拒。
            bool ownsBusy = !alreadyBusy;
            if (ownsBusy && !BeginBusy(_downloadPage.ParseBtn, "解析中")) return;
            SetBusy(true);
            try
            {
                ResetNav();
                // 根目录ID各家不同，勿用"0"。
                _curFid = RootShareFidOf(shareRef.Kind, shareRef.StartFid);
                _share.StartFid = _curFid;
                await LoadDirAsync(_curFid);
                // 🚨阿里/迅雷须转存取直链，勿称免转存。
                bool canFree = LinkRoutePolicy.SupportsNoSaveDirectLink(shareRef.Kind);
                Log("解析成功（" + panName + (canFree ? "，支持免转下载" : "，下载时自动转存")
                    + "）。双击文件夹进入子目录；选中文件后点「下载选中」即可下载。");
                // 2026-12-05历史不记新链接真因：
                RecordShareHistory(shareRef.ShareId,
                    _share.Passcode,
                    string.IsNullOrEmpty(shareRef.StartFid) ? "0" : shareRef.StartFid);
                // 收藏进入→定位该文件。
                TryDrillToFavoriteTarget();
                if (_files.Count == 0)
                    NoticeParse("链接已失效或网络故障");
                else
                    NoticeParse("解析成功，共 " + _files.Count + " 个文件");
                NotifyIfHidden("已解析 " + panName + " 分享",
                    _files.Count > 0
                        ? "共 " + _files.Count + " 个文件。双击托盘图标打开窗口即可下载。"
                        : "该分享的当前目录是空的（文件可能在子目录里）。");
            }
            catch (Exception ex)
            {
                Log(panName + "解析失败: " + ex.Message);
                NoticeParse("链接已失效或网络故障");
                NotifyIfHidden(panName + "解析失败", ex.Message);

                // 失败常见：令牌过期（401）。
                if (shareRef.Kind == PanKind.Aliyun)
                    TryAutoRenewAliyunCredential("解析失败：" + ex.Message);
            }
            finally
            {
                SetBusy(false);
                // 仅还原自开忙态，余归外层。
                if (ownsBusy)
                    await EndBusyAsync(_downloadPage.ParseBtn, t0);
            }
        }

        /// <summary>分享浏览的「根目录 ID」。</summary>
        private static string RootShareFidOf(PanKind kind, string startFid)
        {
            // fid仅夸克/UC有效。
            if (LinkRoutePolicy.ChannelOf(kind) == LinkChannel.QuarkLike)
                return string.IsNullOrEmpty(startFid) ? "0" : startFid;

            switch (kind)
            {
                case PanKind.Aliyun: return "root";
                case PanKind.Xunlei: return "";
                case PanKind.C139: return "root";
                case PanKind.Pan115: return "0";
                case PanKind.Tianyi: return "-11";
                case PanKind.PikPak: return "";
                default: return "0";
            }
        }

        /// <summary>从一段文本里找出**夸克网盘**的分享链接；找不到返回 null。</summary>
        private static string FindQuarkShareUrl(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (text.Length > MaxClipboardScanChars) return null;

            foreach (Match m in ClipboardUrlRx.Matches(text))
            {
                string u = m.Value;
                if (u.IndexOf("/s/", StringComparison.OrdinalIgnoreCase) < 0) continue;

                // URL后常跟中文标点。
                int cut = 0;
                while (cut < u.Length && IsUrlChar(u[cut])) cut++;
                u = u.Substring(0, cut).TrimEnd('.', ',', ';', '!', '?');

                if (!IsQuarkHost(u)) continue;
                return u;
            }
            return null;
        }

        // ---- 目录浏览（分享/网盘） ----

        /// <summary>进入文件夹（**双击**文件夹行触发，见 ）。</summary>
        private async void EnterFolder(ShareFileItem dir)
        {
            // 加载中不响应：旧行可点。
            if (_loadingDir) return;

            _fidStack.Push(_curFid);
            _curFid = dir.Fid;
            _pathList.Add(dir.Name);
            UpdatePathText();
            await LoadDirAsync(dir.Fid);
        }

        /// <summary>双击文件夹进入子目录。 🚨 这是**原版行为**：第三方分支 v2.4 把它改成了「单击直接进入」 并删掉了本处理器，我们**不采纳**那个改动 —— 单击保持"选中"，双击才进目录。</summary>
        internal async void OnFileListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var item = _downloadPage.FileList.SelectedItem as ShareFileItem;
            if (item == null || !item.IsDir)
                return;
            EnterFolder(item);
        }

        /// <summary>缓存键。**必须带上模式**：分享的根 fid 和自己网盘的根 fid 都是 "0"， 不带前缀两个模式会串台（切过去会看到另一个模式的目录）。</summary>
        private string DirCacheKey(string fid)
        {
            return (ShareMode ? "s:" : "d:" + DirCacheAccountTag + ":") + (fid ?? "");
        }

        /// <summary>把一份目录内容铺到界面上：清列表 → 露第一批 → 重起大小求和。</summary>
        private void ApplyDirView(DirCacheEntry entry)
        {
            _curDir = entry;
            SortDirItems(entry.Items);

            // 换目录清筛选词。
            if (!string.IsNullOrEmpty(_fileFilter))
            {
                _fileFilter = "";
                try { _downloadPage.FileFilterBox.Text = ""; } catch { /* _fileFilter 已在上一行清空，过滤结果不再包含旧词；这里只是把筛选框的显示文字清掉，失败时框里留着旧词但列表已按空筛选铺开。 */ }
            }

            _files.Clear();
            entry.RevealCount = 0;
            ResetDirSizeScan();     // 换目录了：上一轮没算完的不再算
            RevealNextBatch();
            UpdateDirMoreHint();
        }

        /// <summary>文件列表滚动：快到底部就继续加载。</summary>
        private void OnFileListScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            try
            {
                var sv = e.OriginalSource as ScrollViewer;
                if (sv == null) return;
                if (e.VerticalChange < 0) return;
                // 距底不足一屏不算到底。
                if (sv.ScrollableHeight - sv.VerticalOffset > sv.ViewportHeight) return;
                LoadMoreItems();
            }
            catch
            {
                // 滚动加载仅优化；失败条目仍在、可重触发，_curDir不变。
            }
        }

        /// <param name="forceRefresh">true = **跳过目录缓存**，强制向网盘重新请求。</param>
        private async Task LoadDirAsync(string fid, bool forceRefresh = false)
        {
            SetBusy(true);
            // 先置加载态，免SetBusy前闪空。
            _loadingDir = true;
            UpdateEmptyStates();
            int token = ++_dirLoadToken;
            try
            {
                // ⚠️forceRefresh=true跳过。
                DirCacheEntry hit;
                if (!forceRefresh && _dirCache.TryGetValue(DirCacheKey(fid), out hit))
                {
                    ApplyDirView(hit);
                    LogDetail("目录来自缓存: 共 " + hit.Items.Count + " 项（未重新请求）");
                    return;
                }

                // ② 首页先显。
                var page = await FetchDirPageAsync(fid, 1);
                if (token != _dirLoadToken) return;   // 期间又切了目录 → 这份结果作废

                var entry = new DirCacheEntry
                {
                    Items = MapDirEntries(page.Items),
                    NextPage = 2,
                    HasMore = page.HasMore,
                };
                _dirCache[DirCacheKey(fid)] = entry;
                ApplyDirView(entry);
                LogDetail("目录加载完成: 本页 " + entry.Items.Count + " 项"
                    + (entry.HasMore ? "，下面还有（往下滑继续加载）" : ""));
            }
            catch (Exception ex)
            {
                // 2026-11-01失败勿只记日志。
                Log("加载目录失败: " + ex.Message);
                try
                {
                    _files.Clear();
                    if (_downloadPage.FileEmptyText != null)
                        _downloadPage.FileEmptyText.Text = "目录加载失败：" + ErrorText.Describe(ex) + "，可以点右上角「刷新」重试。";
                }
                catch
                {
                    // 原因入Log；失败不影响finally的_loadingDir=false与SetBusy(false)。
                }
            }
            finally
            {
                _loadingDir = false;
                SetBusy(false);
                // _files.CollectionChanged已触发UpdateEmptyStates；失败空集补收加载态。
                UpdateEmptyStates();
            }
        }

        // ---- 文件夹大小（后台递归） ----

        /// <summary>已算出的目录大小缓存（缓存键 → 字节数）。</summary>
        private readonly Dictionary<string, long> _dirSizeCache = new Dictionary<string, long>();

        /// <summary>大小缓存的键：与目录缓存同理，带模式前缀 + 账号指纹，免得两个模式/两个账号串台。</summary>
        private string DirSizeKey(string fid)
        {
            // 分享模式带pwdId：fid按分享独立。
            return (ShareMode ? "s:" + (_share.PwdId ?? "") + ":" : "d:" + DirCacheAccountTag + ":")
                 + (fid ?? "");
        }

        /// <summary>当前账号的缓存指纹（形如 0x1a2b3c4d：网盘序号 + 凭证的 FNV-1a 哈希）。</summary>
        private string DirCacheAccountTag
        {
            get
            {
                if (_dirCacheAccountTag != null)
                    return _dirCacheAccountTag;

                string cred = "";
                if (IsLoggedInAny && _settings != null)
                {
                    // 2026-12-26：账号库优先（与 PanCredentialFor 一致，凭证只在账号库时指纹不能为空）。
                    cred = PanCredentialFor(_panAccount.ActiveKind) ?? "";
                }

                // FNV-1a 32位：不可逆。
                uint h = 2166136261;
                for (int i = 0; i < cred.Length; i++)
                {
                    h ^= cred[i];
                    h *= 16777619;
                }
                _dirCacheAccountTag = ((int)_panAccount.ActiveKind).ToString() + "x" + h.ToString("x8");
                return _dirCacheAccountTag;
            }
        }

        private string _dirCacheAccountTag;

        private async Task DrainDirSizeQueueAsync(CancellationToken ct, DirSizeScanContext ctx)
        {
            try
            {
                while (!ct.IsCancellationRequested && _dirSizeQueue.Count > 0)
                {
                    // 🚨模式/账号/分享变⇒作废；勿新客户端旧fid。
                    if (!IsDirSizeContextCurrent(ctx))
                        return;

                    var d = _dirSizeQueue[0];
                    _dirSizeQueue.RemoveAt(0);
                    if (d == null || string.IsNullOrEmpty(d.Fid)) continue;

                    // 预算尽⇒「—」；勿落0（假空）。
                    if (_dirSizeBudget <= 0)
                    {
                        d.DirSizeFailed = true;
                        continue;
                    }
                    try
                    {
                        long total = await SumDirAsync(d.Fid, ct, () => _dirSizeBudget-- > 0, ctx);
                        if (ct.IsCancellationRequested) return;
                        if (!IsDirSizeContextCurrent(ctx)) return;
                        _dirSizeCache[DirSizeKey(d.Fid)] = total;
                        d.DirSize = total;
                    }
                    catch (OperationCanceledException)
                    {
                        // 换目录/网盘取消非失败。
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (ct.IsCancellationRequested) return;
                        if (!IsDirSizeContextCurrent(ctx)) return;
                        d.DirSizeFailed = true;
                        LogDetail("计算文件夹大小失败（" + d.Name + "）：" + ex.Message);
                    }
                }
            }
            finally
            {
                // 仅本代可清「正在跑」，否则双跑。
                if (ctx != null && ctx.Gen == _dirSizeGen)
                    _dirSizeRunning = false;
            }
        }

        internal async void OnRefresh(object sender, RoutedEventArgs e)
        {
            // 刷新→「刷新中…」。
            long t0 = BusyClock();
            if (!BeginBusy(_downloadPage.DriveRefreshBtn, "刷新中")) return;
            try
            {
                // 「刷新」须绕缓存。
                _dirCache.Remove(DirCacheKey(_curFid));
                await LoadDirAsync(_curFid);
            }
            finally
            {
                await EndBusyAsync(_downloadPage.DriveRefreshBtn, t0);
            }
        }

        internal async void OnUp(object sender, RoutedEventArgs e)
        {
            if (_fidStack.Count == 0)
            {
                LogDetail("已在根目录");
                return;
            }
            // ⚠️重入检查先于导航态。
            long t0 = BusyClock();
            if (!BeginBusy(_downloadPage.DriveUpBtn, "返回中")) return;
            try
            {
                _curFid = _fidStack.Pop();
                if (_pathList.Count > 0)
                    _pathList.RemoveAt(_pathList.Count - 1);
                UpdatePathText();
                await LoadDirAsync(_curFid);
            }
            finally
            {
                await EndBusyAsync(_downloadPage.DriveUpBtn, t0);
            }
        }

        // v2.4单击进入不采纳；OnFileListDoubleClick已恢复。

        /// <summary>右键按下时把光标下的行选中（若该行还没被选中）， 这样「下载选中/导出直链」对准的是用户真正点的文件， 且保留已有的多选（右键点在已选中的行上时不破坏多选）。</summary>
        internal void OnFileListRightClick(object sender, MouseButtonEventArgs e)
        {
            var el = e.OriginalSource as System.Windows.DependencyObject;
            while (el != null && !(el is System.Windows.Controls.ListBoxItem))
                el = System.Windows.Media.VisualTreeHelper.GetParent(el);
            var lbi = el as System.Windows.Controls.ListBoxItem;
            if (lbi != null && !lbi.IsSelected)
            {
                _downloadPage.FileList.SelectedItems.Clear();
                lbi.IsSelected = true;
            }

            // ⚠️可见性归OnFileContextMenuOpened；此处仅选中。
        }

        /// <summary>文件列表右键菜单**即将显示**时，按当前模式/网盘决定「免转存下载」是否出现。</summary>
        internal void OnFileContextMenuOpened(object sender, RoutedEventArgs e)
        {
            // 只有支持免转存直链的网盘（夸克 / UC / 移动 / 115网盘）显示该入口。
            if (_downloadPage.NoSaveDownloadMenuItem != null)
            {
                _downloadPage.NoSaveDownloadMenuItem.Visibility =
                    ShareMode && LinkRoutePolicy.SupportsNoSaveDirectLink(_share.Kind)
                        ? Visibility.Visible : Visibility.Collapsed;
            }

            // 🚨2026-11-03加删除可见性。
            bool canDelete = !ShareMode
                && _downloadPage.FileList != null
                && _downloadPage.FileList.SelectedItems != null
                && _downloadPage.FileList.SelectedItems.Count > 0;
            if (_downloadPage.DeleteFileMenuItem != null)
                _downloadPage.DeleteFileMenuItem.Visibility = canDelete ? Visibility.Visible : Visibility.Collapsed;
            if (_downloadPage.DeleteFileSeparator != null)
                _downloadPage.DeleteFileSeparator.Visibility = canDelete ? Visibility.Visible : Visibility.Collapsed;

            // 🚨2026-11-15加收藏。
            bool canFavoriteFile = ShareMode
                && _downloadPage.FileList != null
                && _downloadPage.FileList.SelectedItems != null
                && _downloadPage.FileList.SelectedItems.Count > 0;
            if (_downloadPage.FavoriteFileMenuItem != null)
                _downloadPage.FavoriteFileMenuItem.Visibility = canFavoriteFile ? Visibility.Visible : Visibility.Collapsed;

            // 🚨2026-11-02空菜单兜底：
            var cm = sender as System.Windows.Controls.ContextMenu;
            if (cm == null) return;

            bool anyVisible = false;
            foreach (var item in cm.Items)
            {
                var mi = item as System.Windows.Controls.MenuItem;
                if (mi != null && mi.Visibility == Visibility.Visible)
                {
                    anyVisible = true;
                    break;
                }
                // 非MenuItem也算内容。
            }

            if (!anyVisible)
            {
                // 须异步关：IsOpen=false会重开。
                e.Handled = true;
                // 🚨2026-12-05：BeginInvoke重载写反。
                cm.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() =>
                    {
                        // IsOpen失败仅留不可见菜单。
                        try { cm.IsOpen = false; } catch { }   // 菜单已关，关不掉不影响后续
                    }));
            }
        }

        private void OnFileListSelectAll(object sender, RoutedEventArgs e)
        {
            _downloadPage.FileList.SelectAll();
        }

        // 旧「创建分享链接」入口（OnCreateShareSelected）

        /// <summary>「删除网盘文件」：把选中的文件/文件夹从**夸克网盘**删除（进回收站后再清空）。</summary>
        /// <summary>右键菜单「删除文件」的入口。</summary>
        internal void OnDeleteSelectedFiles(object sender, RoutedEventArgs e)
        {
            OnDeleteCloudSelected(sender, e);
        }

        private async void OnDeleteCloudSelected(object sender, RoutedEventArgs e)
        {
            if (!IsLoggedInAny) { RequireLogin("删除网盘文件"); return; }
            if (ShareMode) { Log("「删除网盘文件」只在「我的网盘」模式下可用（分享里的文件属于分享者）"); return; }

            var selected = _downloadPage.FileList.SelectedItems.Cast<ShareFileItem>().ToList();
            if (selected.Count == 0) { Log("没有选中任何文件"); return; }

            // 2026-12-04：清回收站仅夸克/UC。
            string purgeTip = OwnIsQuarkLike
                ? "删除后会一并清空回收站，无法恢复。"
                : "删除后文件会移入网盘「回收站」，空间不会立刻释放；要到网盘网页版清空回收站才算彻底删除。";
            var ans = AppDialog.Show(this,
                string.Format("确定从网盘删除选中的 {0} 项吗？\n\n{1}", selected.Count, purgeTip),
                "删除网盘文件", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (ans != MessageBoxResult.Yes) return;

            var fids = selected.Select(f => f.Fid).Where(f => !string.IsNullOrEmpty(f)).ToList();
            if (fids.Count == 0) return;

            // 🚨🚨阿里/迅雷不能删（2026-11-04）：
            SetBusy(true);
            try
            {
                LogDetail("正在删除网盘文件 " + fids.Count + " 项…");

                if (OwnIsQuarkLike)
                {
                    // 夸克/UC：当前账号QuarkClient（keepalive）。
                    await _panAccount.Client.DeleteAsync(fids);
                    // 清回收站为附加；失败须记日志。
                    try { await _panAccount.Client.PurgeRecycleAsync(fids); }
                    catch (Exception pex) { LogDetail("清空回收站没成功（文件已在回收站里，不影响删除）: " + pex.Message); }
                }
                else
                {
                    // 阿里/迅雷：provider.DeleteFilesAsync。
                    var provider = _panAccount.OwnProvider ?? CreateProviderFor(_panAccount.ActiveKind);
                    if (provider == null)
                        throw new InvalidOperationException("这家网盘的客户端未就绪，请重新登录后再试。");
                    await provider.DeleteFilesAsync(fids);
                }

                Log("已从网盘删除 " + fids.Count + " 项。");
                // 🚨须forceRefresh。
                await LoadDirAsync(_curFid, forceRefresh: true);
                // 🚨🚨2026-11-14删成功≠已无。
                var stillThere = new List<string>();
                try
                {
                    if (_curDir != null && _curDir.Items != null)
                    {
                        var want = new HashSet<string>(fids, StringComparer.Ordinal);
                        foreach (var it in _curDir.Items)
                            if (it != null && !string.IsNullOrEmpty(it.Fid) && want.Contains(it.Fid))
                                stillThere.Add(it.Name);
                    }
                }
                catch
                {
                    // 回读仅附加；读不到_curDir视为无残留。
                }
                if (stillThere.Count > 0)
                {
                    Log("删除已提交，但列表里仍显示 " + stillThere.Count + " 项："
                        + string.Join("、", stillThere.Take(5)));
                    AppDialog.Show(this,
                        "网盘已受理删除，但列表里还有 " + stillThere.Count + " 项没消失：\n\n"
                        + string.Join("、", stillThere.Take(5))
                        + (stillThere.Count > 5 ? " 等" : "") + "\n\n"
                        + "这些文件多半只是进了网盘的「回收站」，并没有真正删除，"
                        + "所以还会显示、也取不到直链。可以到网盘网页版清空回收站，"
                        + "或者稍后点「刷新」再看一次。",
                        "删除未完全生效", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                // 删除后刷新账号容量。
                await RefreshCapacityAsync();
            }
            catch (Exception ex)
            {
                Log("删除网盘文件失败: " + ex.Message);
                // 主动删除失败须可见。
                AppDialog.Show(this,
                    "删除没能完成：" + ex.Message + "\n\n"
                    + "已删掉的部分不会恢复。可以刷新列表看看实际结果，或稍后重试。",
                    "删除失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>把当前导航状态换算成面包屑（根 → 当前）。</summary>
        private List<Crumb> BuildCrumbs()
        {
            var chain = _fidStack.ToList();   // 栈顶在前
            chain.Reverse();                  // → 根在最前

            // 2026-12-26：栈与路径层数必须严格对齐（根 + N 层 = N+1 个 fid）。
            // 不同步时旧版把越界层统统回退成 _curFid，点面包屑会跳回当前目录而路径继续变长，
            // 面包屑就越点越重叠（115 嵌套 GeZi/t_xxx 目录实测出现）。这里以栈为准截断多余层。
            int maxDepth = chain.Count > 0 ? chain.Count - 1 : 0;
            while (_pathList.Count > maxDepth)
                _pathList.RemoveAt(_pathList.Count - 1);

            var list = new List<Crumb>();
            list.Add(new Crumb
            {
                Name = "根目录",
                Fid = chain.Count > 0 ? chain[0] : "0",
                IsCurrent = _pathList.Count == 0,
            });
            for (int i = 0; i < _pathList.Count; i++)
            {
                list.Add(new Crumb
                {
                    Name = _pathList[i],
                    Fid = chain[i + 1],
                    IsCurrent = i == _pathList.Count - 1,
                });
            }
            return list;
        }

        /// <summary>重建目录路径条。祖先层画成可点的小按钮（悬停高亮，见 BreadcrumbButton 样式）， 当前层画成不可点的普通文字（主色 + 半粗）。</summary>
        private void UpdatePathText()
        {
            try
            {
                if (_downloadPage.DrivePathBar == null) return;
                _downloadPage.DrivePathBar.Children.Clear();

                var crumbs = BuildCrumbs();
                var sepStyle = (Style)FindResource("TertiaryText");
                for (int i = 0; i < crumbs.Count; i++)
                {
                    if (i > 0)
                    {
                        _downloadPage.DrivePathBar.Children.Add(new TextBlock
                        {
                            Text = "/",
                            Style = sepStyle,
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                    }
                    _downloadPage.DrivePathBar.Children.Add(MakeCrumbElement(crumbs[i], i));
                }

                // 路径超宽滚最右，显当前层。
                if (_downloadPage.DrivePathScroll != null)
                {
                    _downloadPage.DrivePathScroll.UpdateLayout();
                    _downloadPage.DrivePathScroll.ScrollToRightEnd();
                }
            }
            catch
            {
                // 面包屑纯显示；_fidStack/_pathList/_curFid已更新，下次重画。
            }
        }

        /// <summary>画面包屑的一节：祖先 = 可点按钮；当前层 = 普通文字。</summary>
        private UIElement MakeCrumbElement(Crumb crumb, int level)
        {
            if (crumb.IsCurrent)
            {
                return new TextBlock
                {
                    Text = crumb.Name,
                    Style = (Style)FindResource("BreadcrumbCurrent"),
                };
            }

            var btn = new Button
            {
                Content = crumb.Name,
                Style = (Style)FindResource("BreadcrumbButton"),
                // 存层号非fid，跳转重建_fidStack/_pathList。
                Tag = level,
            };
            btn.Click += OnBreadcrumbClick;
            return btn;
        }

        /// <summary>点面包屑的某一节 = 直接跳到那一层。</summary>
        private async void OnBreadcrumbClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null || !(btn.Tag is int))
                return;

            // 加载中不跳（同EnterFolder），免与返回结果冲突。
            if (_loadingDir) return;

            int level = (int)btn.Tag;
            if (level < 0) return;

            var crumbs = BuildCrumbs();
            if (level >= crumbs.Count) return;
            if (crumbs[level].IsCurrent) return;   // 点的就是当前层，不用动

            // 导航态重建至目标层。
            string targetFid = crumbs[level].Fid;
            bool sameDir = string.Equals(targetFid, _curFid, StringComparison.Ordinal);
            _fidStack.Clear();
            for (int i = 0; i < level; i++)
                _fidStack.Push(crumbs[i].Fid);
            _pathList.Clear();
            for (int i = 1; i <= level; i++)
                _pathList.Add(crumbs[i].Name);
            _curFid = targetFid;

            UpdatePathText();
            LogDetail("已跳到目录：" + string.Join(" / ", _pathList));
            // 2026-12-26：目标 fid 等于当前 fid＝目录内容没变，只重建导航文字，不再重复加载（防路径越叠越长）。
            if (sameDir)
                return;
            await LoadDirAsync(_curFid);
        }

        /// <summary>导出种类的显示名（日志与提示里用）。</summary>
        private static string FormatName(LinkExporter.Format format)
        {
            switch (format)
            {
                case LinkExporter.Format.Aria2: return "aria2c 命令";
                case LinkExporter.Format.Curl: return "curl 命令";
                case LinkExporter.Format.MotrixGui: return "Motrix 界面";
                case LinkExporter.Format.Labeled: return "纯直链";
                default: return "纯直链";
            }
        }
    }
}

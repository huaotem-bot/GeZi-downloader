// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// MainWindow partial（拆分自 MainWindow.Download.cs）：取链、刷新链接与入队建任务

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
        /// <summary>分批取链并累计结果（「获取直链 / 导出直链」用）。</summary>
        private async Task<List<DownloadItem>> FetchItemsChunkedAsync(
            List<ShareFileItem> files, CancellationToken ct, bool forceNoSave = false)
        {
            const int ChunkSize = 30;
            var all = new List<DownloadItem>();
            int done = 0;

            try
            {
                for (int i = 0; i < files.Count; i += ChunkSize)
                {
                    ct.ThrowIfCancellationRequested();
                    var chunk = files.Skip(i).Take(ChunkSize).ToList();

                    List<DownloadItem> part;
                    try
                    {
                        part = await GetDownloadItemsAsync(chunk, ct, forceNoSave);
                    }
                    catch (CapacityDowngradeException) when (!forceNoSave)
                    {
                        Log("网盘空间不足，后续文件改为免转存直接下载。");
                        forceNoSave = true;
                        part = await GetDownloadItemsAsync(chunk, ct, true);
                    }

                    if (part != null && part.Count > 0) all.AddRange(part);
                    done += chunk.Count;

                    // 分批才报进度。
                    if (files.Count > ChunkSize)
                    {
                        LogDetail("正在取直链 " + done + "/" + files.Count + "…");
                        SetIslandChainProgress(done, files.Count, "正在准备直链");
                    }
                }
            }
            finally
            {
                ClearIslandChainProgress();
            }
            return all;
        }

        /// <summary>把取到直链的文件组装成下载任务 （唯一目标路径、连接数分配、续传上下文）。</summary>
        private async Task<List<DownloadJob>> BuildJobs(List<DownloadItem> items, PanKind srcKind,
            CancellationToken ct, HashSet<string> takenDests)
        {
            // 批入口取一次策略。
            DownloadPolicy policy = UiPolicy;
            var jobs = new List<DownloadJob>();
            if (items == null || items.Count == 0)
                return jobs;

            // 按大小分连接。
            // 🚨2026-11-07：须带srcKind，否则per-pan设置无效。
            var alloc = AllocateThreads(items.Select(x => x.Size).ToList(), srcKind);
            LogAllocation(alloc);

            int skippedExisting = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var it = items[i];
                string destDir = Path.Combine(EffectiveOutDir(), it.RelDir ?? "");
                try { Directory.CreateDirectory(destDir); }
                catch (Exception ex) { Log("创建下载目录失败: " + destDir + " — " + ex.Message); continue; }
                // 2026-12-22（issue #59）：已完整存在→跳过；断点还在→复用原路径；否则唯一命名。
                string dest = ResolveEnqueueDest(destDir, it.Name, it.Size, takenDests);
                if (dest == null) { skippedExisting++; continue; }
                var item = it;   // 闭包捕获：每次循环一个新变量，避免所有回调指向同一个
                jobs.Add(new DownloadJob
                {
                    Name = item.Name, Url = item.Url, Dest = dest,
                    // 2026-12-22（issue #44）：列表大小存进任务，收尾与直链长度交叉比对防预览流假完成。
                    ExpectedSize = item.Size,
                    // 2026-12-21：限速/恢复这类状态变化走灵动岛提示，让用户明确感知（不让他以为是 bug）。
                    Notice = msg => RunOnUi(() => ShowIslandNotice(msg)),
                    // 降速自愈随换链。
                    EnableSpeedHeal = _settings.AltLinks > 1,
                    // 链龄起点：排队久先换链。
                    UrlIssuedUtc = DateTime.UtcNow,
                    // T71：链声明过期（夸克/UC300秒、阿里4小时、迅雷随分享）。
                    UrlExpiresUnix = LinkQuality.ExpiresUnix(item.Url),
                    Cookie = string.IsNullOrEmpty(item.GuestCookie) ? DownloadCookie : item.GuestCookie,
                    // 🚨2026-11-22：续期用新Cookie；切号回调null退快照。
                    CookieProvider = () =>
                    {
                        string live = LiveCookieFor(srcKind, item.AccountKey);
                        return !string.IsNullOrEmpty(live) ? live : item.GuestCookie;
                    },
                    Referer = OwnDownloadReferer,
                    UserAgent = OwnDownloadUserAgent,
                    Origin = OwnDownloadOrigin,
                    UseOpenSsl = OwnDownloadUseOpenSsl,
                    UseH2 = GeZi.DownloadEngine.Models.H2Switch.Enabled,
                    // 按任务来源限流。
                    MaxParallelCount = ThreadsFor(srcKind),
                    // 总速上限（0=不限）。
                    MaxTotalSpeedBytes = TotalSpeedCapBytes,
                    // 慢链下限按网盘；阿里/UC配额低。
                    SlowFloorBps = SlowFloorFor(srcKind),
                    // 2026-11-05：数据面补客户端头。
                    PanKind = (int)srcKind,
                    // 🚨2026-11-14：快速校验（默认关）。
                    StrictVerify = policy.StrictVerify,
                    ExtraHeaders = DownloadExtraHeadersFor(srcKind),
                    Threads = CapThreadsByLink(i < alloc.Length ? alloc[i] : ThreadsFor(srcKind), item.MaxConnections),
                    MaxConnections = item.MaxConnections,
                    Md5 = item.Md5, Sha1 = item.Sha1, Sha256 = item.Sha256,
                    // 分片根目录：空=同级；非空可跨盘。
                    PartsRoot = string.IsNullOrWhiteSpace(policy.PartsRoot) ? null : policy.PartsRoot,
                    // 2026-11-04：源指纹（BuildSourceKey）。
                    SourceKey = BuildSourceKey(item.Size, (int)srcKind, item.Fid),
                    // 直链签名时效，须自动换链。
                    LinkRefresher = ct2 => RefreshLinkAsync(item, ct2),
                    AlternateUrls = await ResolveAlternateUrlsAsync(item, ct).ConfigureAwait(true),
                    AlternateUrlsRefresher = c => ResolveAlternateUrlsAsync(item, c),
                    // 免转存→勿承诺续传。
                    ResumeCannotRefresh = item.FromShare,
                    // 续传入「未完成任务」，重启可续。
                    Pending = new PendingInfo
                    {
                        PwdId = _share.PwdId, Stoken = _share.Stoken,
                        Passcode = item.Passcode,   // 从 item 拿（await 之后不在 UI 线程）
                        Fid = item.Fid, Token = item.Token,
                        FromShare = item.FromShare, RelDir = item.RelDir ?? "",
                        Dest = dest, Size = item.Size,
                        Md5 = item.Md5, Sha1 = item.Sha1, Sha256 = item.Sha256,
                        // 重解析上下文（换stoken）。
                        StartFid = item.StartFid, ShareRelDir = item.ShareRelDir,
                        PanKind = (int)srcKind,
                        // 🚨2026-11-14：记账号指纹防串。
                        AccountTag = ComputeAccountTag((int)srcKind),
                        // 🚨2026-11-03：链接+fid入续传。
                        ShareUrl = item.ShareUrl ?? _share.ShareUrl,
                        SavedFid = item.SavedFid,
                    },
                });
                TrackItemForDest(dest, item);
            }
            if (skippedExisting > 0)
                Log("已跳过 " + skippedExisting + " 个本地已完整存在的文件。");
            return jobs;
        }

        private async Task<List<ShareFileItem>> CollectFilesAsync(IEnumerable<ShareFileItem> items,
            string relPrefix, int depth, CancellationToken ct = default(CancellationToken),
            Action onFileFound = null)
        {
            var result = new List<ShareFileItem>();
            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();   // 每一层每个条目都查一次 → 终止响应足够快
                if (it.IsDir)
                {
                    if (depth >= 40)
                        continue;
                    List<QuarkFileEntry> children;
                    try
                    {
                        // ⚠️须显式分支；catch为跳过。
                        if (!ShareMode)
                        {
                            children = new List<QuarkFileEntry>(
                                await OwnListDirAsync(it.Fid).ConfigureAwait(true));
                        }
                        else if (UsesProvider)
                        {
                            var page = await FetchOtherPanDirPageAsync(it.Fid, 1)
                                .ConfigureAwait(true);
                            children = page.Items;
                        }
                        else
                        {
                            children = await ShareClient.ShareDetailAsync(_share.PwdId, _share.Stoken, it.Fid);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;   // 取消不能被下面的"容错 continue"吞掉
                    }
                    catch
                    {
                        continue;
                    }
                    ct.ThrowIfCancellationRequested();
                    var kids = children.Select(c => new ShareFileItem
                    {
                        Fid = c.Fid, Name = c.Name, Size = c.Size, IsDir = c.IsDir, Token = c.Token,
                        ModifiedAtUtc = c.ModifiedAtUtc,
                    }).ToList();
                    var sub = await CollectFilesAsync(
                        kids, Path.Combine(relPrefix, PathUtil.SanitizeFileName(it.Name)), depth + 1, ct,
                        onFileFound);
                    result.AddRange(sub);
                }
                else
                {
                    result.Add(new ShareFileItem
                    {
                        Fid = it.Fid, Name = it.Name, Size = it.Size, IsDir = false,
                        Token = it.Token, RelDir = relPrefix,
                        ModifiedAtUtc = it.ModifiedAtUtc,
                    });
                    if (onFileFound != null)
                        onFileFound();
                }
            }
            return result;
        }

        private async Task<List<DownloadItem>> GetDownloadItemsAsync(List<ShareFileItem> files,
            CancellationToken ct = default(CancellationToken), bool forceNoSave = false)
        {
            if (ShareMode)
            {
                // 🚨provider 通道（阿里/迅雷/移动/115网盘/天翼/PikPak）须走provider取链（2026-10-25）。
                if (LinkRoutePolicy.IsProviderKind(_share.Kind))
                {
                    LogDetail("按「" + PanUrlParser.DisplayNameOf(_share.Kind) + "」的取链方式入队。");
                    if (forceNoSave)
                    {
                        LogDetail("按你的选择走「免转存」路径：不写入网盘，直接从分享取链。");
                        return await NoSaveGetItemsAsync(files, ct);
                    }
                    var saver = _share.Provider as IPanShareSaver;
                    if (saver != null)
                    {
                        try
                        {
                            LogDetail("已登录，走「转存→取直链」路径（更稳定）");
                            return await SaveProviderShareAsync(saver, files, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex) when (IsCapacityMessageText(ex.Message))
                        {
                            if (LinkRoutePolicy.SupportsNoSaveDirectLink(_share.Kind))
                            {
                                Log("网盘容量不足，已自动改用「免转存」路径取直链（不写入网盘）。");
                                return await NoSaveGetItemsAsync(files, ct);
                            }
                            throw;
                        }
                    }
                    Log("「" + PanUrlParser.DisplayNameOf(_share.Kind) + "」不支持转存，只能免转下载。");
                    return await NoSaveGetItemsAsync(files, ct);
                }

                // 显式免转存入口。
                if (forceNoSave)
                {
                    LogDetail("按你的选择走「免转存」路径：不写入网盘，直接从分享取链。");
                    return await NoSaveGetItemsAsync(files, ct);
                }

                // ⚠️按分享家取Cookie；2026-12-26 账号库优先（凭证只在账号库时旧版判成未登录，跳过转存）。
                string shareCookie = PanCredentialFor(_share.Kind);
                bool loggedIn = !string.IsNullOrEmpty(shareCookie);
                if (loggedIn)
                {
                    LogDetail("已登录，走「转存→取直链」路径（更稳定）");
                    try
                    {
                        return await SaveAndGetItemsAsync(files, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;   // 终止入队：原样上抛，不能被下面的"容量降级"当成失败处理
                    }
                    catch (CapacityDowngradeException)
                    {
                        // 直接从分享取链，免整批失败。
                        Log("网盘容量不足，已自动改用「免转存」路径取直链（不写入网盘）。");
                        ct.ThrowIfCancellationRequested();
                        return await NoSaveGetItemsAsync(files, ct);
                    }
                }
                LogDetail("未登录，走「免转存」路径（游客可能受额度限制）");
                return await NoSaveGetItemsAsync(files, ct);
            }
            return await DriveGetItemsAsync(files, ct);
        }

        /// <summary>取一批文件的直链（UI 侧薄包装）。</summary>
        /// <param name="transit">true = 这些 fid 在「转存用的中转文件夹」里，归属**当前分享那一家**的账号， 必须用 取链，而不是当前登录账号的客户端。</param>
        private async Task<Dictionary<string, DownloadLink>> FetchUrlsWithRetryAsync(
            List<LinkTarget> targets, bool fromShare, CancellationToken ct = default(CancellationToken),
            bool transit = false)
        {
            // 这些网盘只跑一轮；失败交给任务层换链，而换链会复用已转存的 fid。
            var options = fromShare && !transit
                && LinkRoutePolicy.IsProviderKind(_share.Kind)
                ? new GeZi.Providers.Shared.LinkFetchOptions { DelaysMs = new[] { 0 } }
                : null;

            var outcome = await LinkFetchPipeline.FetchAsync(
                targets,
                // ⚠️每次走属性，勿快照；切号会喂错链。
                fid => LinkCacheForAccount.GetLink(fid),
                link => LinkCacheForAccount.PutLink(link),
                batch => FetchBatchAsync(batch, fromShare, transit),
                LogDetail, Log, ct, options);
            return outcome.Links;
        }

        /// <summary>取一批的原始实现（路由 → 网关）。</summary>
        private async Task<List<DownloadLink>> FetchBatchAsync(IList<LinkTarget> batch, bool fromShare,
            bool transit = false)
        {
            // 取链路唯LinkRoutePolicy。
            switch (LinkRoutePolicy.Decide(transit, fromShare, ShareMode, _share.Kind, _panAccount.ActiveKind))
            {
                case LinkFetchRoute.Transit:
                    // 取链须TransitClient（分享家），勿_panAccount.Client。
                    return await LinkFetchGateway
                        .FetchTransitAsync(TransitClient, batch).ConfigureAwait(true);

                case LinkFetchRoute.PanProviderShare:
                    // 阿里/迅雷分享：provider免转存。
                    return await LinkFetchGateway
                        .FetchProviderShareAsync(_share.Provider, _share.ShareRef, batch).ConfigureAwait(true);

                case LinkFetchRoute.QuarkShare:
                    return await LinkFetchGateway
                        .FetchQuarkShareAsync(ShareClient, _share.PwdId, _share.Stoken, batch).ConfigureAwait(true);

                default:
                {
                    // 自有网盘：夸克/UC活客户端，阿里/迅雷provider。
                    var files = new List<PanFileEntry>(batch.Count);
                    foreach (var t in batch)
                    {
                        files.Add(new PanFileEntry
                        {
                            Fid = t.Fid,
                            Token = t.Token ?? "",
                            Name = t.Name ?? "",
                        });
                    }
                    var links = await OwnLinksAsync(files).ConfigureAwait(true);
                    return links == null ? new List<DownloadLink>() : new List<DownloadLink>(links);
                }
            }
        }

        /// <summary>重新获取某个文件的直链。</summary>
        /// <summary>取多条备用直链，供分片分流使用。</summary>
        private async Task<IList<string>> ResolveAlternateUrlsAsync(DownloadItem item, CancellationToken ct)
        {
            // 2026-12-20：同一个文件的换链**串行化**。多分片同时失败会并发进来，
            string gateKey = item == null ? "" : (item.Fid ?? "") + "|" + (item.Name ?? "");
            SemaphoreSlim gate = AltLinkGateFor(gateKey);
            if (gate != null)
                await gate.WaitAsync(ct).ConfigureAwait(true);
            try
            {
            // 2026-11-21：改读配置文件，环境变量可覆盖。
            if (_altLinksUnavailable)
            {
                LogDetail("多直链：本轮已确认拿不到多条不同链，不再重试（换链走单链取链）。");
                return null;
            }

            int want = 1;
            string env = null;
            try
            {
                env = Environment.GetEnvironmentVariable("GEZI_ALT_LINKS");
                int n;
                if (!string.IsNullOrEmpty(env) && int.TryParse(env, out n)) want = n;
                else if (_settings != null) want = _settings.AltLinks;
            }
            catch { want = 1; }

            if (want < 2)
            {
                // 原静默，不知多链是否开。
                LogDetail("多直链：配置 AltLinks=" + (_settings == null ? "?" : _settings.AltLinks.ToString())
                    + "，环境变量=" + (env ?? "未设置") + " → 实际 " + want + " 条，走单链。");
                return null;
            }
            if (want > 5) want = 5;   // 再多就是明显的异常客户端特征

            // 仅大文件分流；小文件多取链不划算。
            if (item == null || item.Size < 200L * 1024 * 1024)
            {
                LogDetail("多直链：文件小于 200 MB（" + (item == null ? -1 : item.Size) + " 字节），不取多链。");
                return null;
            }

            var list = new List<string>(want);
            for (int i = 0; i < want; i++)
            {
                try
                {
                    string u = await RefreshLinkAsync(item, ct).ConfigureAwait(true);
                    if (string.IsNullOrEmpty(u))
                    {
                        LogDetail("多直链：第 " + (i + 1) + "/" + want + " 次取链返回空。");
                        continue;
                    }
                    if (list.Contains(u))
                    {
                        // 若总落此⇒服务端短时同签名，「N链」不成立。
                        LogDetail("多直链：第 " + (i + 1) + "/" + want + " 次取到 "
                            + LinkFingerprint(u) + "，与前序重复，丢弃。");
                        continue;
                    }
                    list.Add(u);
                    LogDetail("多直链：第 " + (i + 1) + "/" + want + " 次取到 " + LinkFingerprint(u) + "，新链。");
                }
                catch (Exception ex)
                {
                    // 单次失败可容忍，凑几条。
                    LogDetail("多直链：第 " + (i + 1) + "/" + want + " 次取链异常：" + ex.Message);
                }
            }

            if (list.Count < 2)
            {
                // 本轮不再试，免打N次接口（23018风控）。
                _altLinksUnavailable = true;
                LogDetail("多直链：只拿到 " + list.Count + " 条唯一链（要 ≥2 才建池），"
                    + "退回单链，本轮不再尝试。");
                return null;
            }
            // 连接池按host分；同host多链能否叠加看服务端——此日志为判据。
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string u in list)
            {
                try { hosts.Add(new Uri(u).Authority); }
                catch
                {
                    // 仅统计host数写LogDetail；失败链仍参与分配。
                }
            }
            LogDetail("多直链分流：已取到 " + list.Count + " 条直链，分布在 " + hosts.Count
                + " 个主机（" + string.Join("、", hosts) + "），分片按起点取模分配。");
            return list;
            }
            finally
            {
                if (gate != null)
                    gate.Release();
            }
        }

        /// <summary>每个文件一把换链闸门：同一文件同时只允许一次取链/转存。</summary>
        private SemaphoreSlim AltLinkGateFor(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;
            lock (_altLinkGateLock)
            {
                SemaphoreSlim gate;
                if (!_altLinkGates.TryGetValue(key, out gate))
                {
                    gate = new SemaphoreSlim(1, 1);
                    _altLinkGates[key] = gate;
                }
                return gate;
            }
        }

        private readonly object _altLinkGateLock = new object();

        private readonly Dictionary<string, SemaphoreSlim> _altLinkGates =
            new Dictionary<string, SemaphoreSlim>(StringComparer.Ordinal);

        /// <summary>直链的不可逆指纹：只用于日志判断「两次取链拿到的是不是同一条」。</summary>
        private static string LinkFingerprint(string url)
        {
            try
            {
                var u = new Uri(url);
                using (var md5 = System.Security.Cryptography.MD5.Create())
                {
                    byte[] h = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(url));
                    return u.Authority + "#" + BitConverter.ToString(h, 0, 4).Replace("-", "").ToLowerInvariant();
                }
            }
            catch
            {
                return "无法解析";
            }
        }

        private async Task<string> RefreshLinkAsync(DownloadItem item, CancellationToken ct)
        {
            if (item == null || string.IsNullOrEmpty(item.Fid))
                return null;

            // 2026-12-23：同一文件的换链串行化，避免多分片同时失败并发取链。
            string gateKey = (item.Fid ?? "") + "|" + (item.Name ?? "");
            SemaphoreSlim gate = AltLinkGateFor(gateKey);
            if (gate != null)
                await gate.WaitAsync(ct).ConfigureAwait(true);
            try
            {
                return await RefreshLinkCoreAsync(item, ct).ConfigureAwait(true);
            }
            finally
            {
                if (gate != null) gate.Release();
            }
        }

        private async Task<string> RefreshLinkCoreAsync(DownloadItem item, CancellationToken ct)
        {
            if (item == null || string.IsNullOrEmpty(item.Fid))
                return null;

            // 🚨2026-11-22：换链用item上下文；重则取到别账号同名文件。
            PanKind kind = item.PanKind;

            // 照常取，真换号必败。
            string mismatch = CheckItemAccountMismatch(item);
            if (!string.IsNullOrEmpty(mismatch))
                Log("换链提示「" + item.Name + "」：" + mismatch);

            // 先查可省调用；但须绕缓存，否则坏链死循环。
            LinkCacheForAccount.Invalidate(item.Fid);

            List<DownloadLink> links;
            if (item.FromShare && LinkRoutePolicy.IsProviderKind(kind))
            {
                // 🚨2026-11-22：原用UsesProvider+_share.Provider。
                var shareProvider = ProviderForKind(kind);
                if (shareProvider == null)
                {
                    LogDetail("换链失败：当前没有可用的 " + PanUrlParser.DisplayNameOf(kind)
                        + " 会话（这条任务来自该网盘的分享）");
                    return null;
                }

                try
                {
                    // 2026-12-20：先拿**已经转存过的那份**取新直链。
                    // 换链又走一次「转存」会在网盘里多出一份 (1)(2)…，用户实测一个任务堆了五份。
                    string savedFid = item.SavedFid;
                    if (string.IsNullOrEmpty(savedFid) && item.StoredIds != null && item.StoredIds.Count > 0)
                        savedFid = item.StoredIds[item.StoredIds.Count - 1];
                    if (!string.IsNullOrEmpty(savedFid))
                    {
                        try
                        {
                            var own = await OwnLinksForKindAsync(kind, new List<PanFileEntry>
                            {
                                new PanFileEntry { Fid = savedFid, Token = "" },
                            }).ConfigureAwait(false);
                            var hitOwn = LinkPick.FirstUsable(own == null ? null : own.ToList());
                            if (hitOwn != null && !string.IsNullOrEmpty(hitOwn.DownloadUrl))
                            {
                                LinkCacheForAccount.Put(item.Fid, hitOwn.DownloadUrl);
                                LogDetail("换链：复用已转存副本重新取直链（未重复转存）：" + item.Name);
                                item.GuestCookie = hitOwn.GuestCookie;
                                return hitOwn.DownloadUrl;
                            }
                        }
                        catch (Exception ownEx)
                        {
                            LogDetail("用已转存副本换链失败，改走重新转存：" + ownEx.Message);
                        }
                    }

                    var oneTarget = new List<LinkTarget>
                    {
                        new LinkTarget { Fid = item.Fid, Name = item.Name, Size = item.Size, Token = item.Token ?? "" },
                    };
                    var fresh = await LinkFetchGateway
                        .FetchProviderShareAsync(shareProvider, BuildShareRefForItem(item), oneTarget, ct)
                        .ConfigureAwait(false);
                    var hit2 = LinkPick.FirstUsable(fresh);
                    if (hit2 != null)
                    {
                        // 再转存→记下并落盘，终态删；复用命中→只记 fid（不登记清理，副本可能被别的任务使用）。
                        if (!string.IsNullOrEmpty(hit2.StoredId))
                        {
                            NoteStored(item, kind, hit2.StoredId);
                            item.SavedFid = hit2.StoredId;
                        }
                        else if (!string.IsNullOrEmpty(hit2.ReusedStoredId))
                        {
                            item.SavedFid = hit2.ReusedStoredId;
                        }
                        LinkCacheForAccount.Put(item.Fid, hit2.DownloadUrl);
                        item.GuestCookie = hit2.GuestCookie;
                        return hit2.DownloadUrl;
                    }
                }
                catch (Exception ex)
                {
                    LogDetail("刷新直链失败（" + PanUrlParser.DisplayNameOf(_share.Kind) + "）: " + ex.Message);
                }
                return null;
            }

            if (item.FromShare)
            {
                // 回调不能读PassBox。
                // 🚨2026-11-22：改用item的PwdId/Stoken与任务网盘client。
                var shareClient = ClientForKind(kind);
                if (shareClient == null)
                {
                    LogDetail("换链失败：当前没有可用的 " + PanUrlParser.DisplayNameOf(kind)
                        + " 客户端（这条任务来自该网盘的分享）");
                    return null;
                }

                string url = await GetShareLinkWithReResolveAsync(
                    shareClient, item.Fid, item.Token, item.PwdId, item.Stoken, item.Passcode,
                    item.StartFid, item.ShareRelDir,
                    (freshStoken, freshToken) =>
                    {
                        // 新凭证只回写本任务，勿动全局_share.Stoken。
                        item.Stoken = freshStoken;
                        item.Token = freshToken;
                    }, ct).ConfigureAwait(false);
                if (url != null)
                    LinkCacheForAccount.Put(item.Fid, url);   // 新链写回缓存，供后续同类操作复用
                return url;
            }
            else
            {
                // 按任务网盘取客户端（夸克/UC→QuarkClient，阿里/迅雷→provider）。
                var one = new List<PanFileEntry>
                {
                    new PanFileEntry { Fid = item.Fid, Token = item.Token ?? "" },
                };
                links = (await OwnLinksForKindAsync(kind, one).ConfigureAwait(false)).ToList();
            }

            if (links == null)
                return null;
            var hit = LinkPick.FirstUsable(links);
            string u = hit == null ? null : hit.DownloadUrl;
            if (u != null)
            {
                // 新链哈希更新到item。
                item.Md5 = hit.Md5;
                item.Sha1 = hit.Sha1;
                item.Sha256 = hit.Sha256;
                item.GuestCookie = hit.GuestCookie;
                // 自有网盘重取也可能再转存。
                if (!string.IsNullOrEmpty(hit.StoredId))
                {
                    // 兜底用DownloadPanKind；记错则找错客户端。
                    PanKind storedKind = item.StoredKind == default(PanKind) ? item.PanKind : item.StoredKind;
                    NoteStored(item, storedKind, hit.StoredId);
                    item.SavedFid = hit.StoredId;
                }
                else if (!string.IsNullOrEmpty(hit.ReusedStoredId))
                {
                    item.SavedFid = hit.ReusedStoredId;
                }
                LinkCacheForAccount.PutLink(hit);   // 新链写回缓存，供后续同类操作复用
            }
            return u;
        }

        /// <summary>这条任务所属网盘的 QuarkClient（夸克/UC）。</summary>
        private QuarkClient ClientForKind(PanKind kind)
        {
            QuarkClient c;
            if (_panAccount.QuarkCache.TryGetValue(kind, out c) && c != null)
                return c;
            if (_panAccount.ActiveKind == kind && _panAccount.Client != null)
                return _panAccount.Client;
            return null;
        }

        /// <summary>这条任务所属网盘的 provider（阿里/迅雷）。</summary>
        private IPanProvider ProviderForKind(PanKind kind)
        {
            IPanProvider p;
            if (_panAccount.ProviderCache.TryGetValue(kind, out p) && p != null)
                return p;
            if (_panAccount.ActiveKind == kind && _panAccount.OwnProvider != null)
                return _panAccount.OwnProvider;
            return null;
        }

        /// <summary>按任务自己的字段重建分享引用（阿里/迅雷分享换链要用）。</summary>
        private PanShareRef BuildShareRefForItem(DownloadItem item)
        {
            return new PanShareRef
            {
                Kind = item.PanKind,
                ShareId = item.PwdId ?? "",
                Passcode = item.Passcode ?? "",
                StartFid = string.IsNullOrEmpty(item.StartFid) ? "0" : item.StartFid,
                RawUrl = item.ShareUrl ?? "",
            };
        }

        /// <summary>按指定网盘取自有网盘的直链。</summary>
        private async Task<IReadOnlyList<DownloadLink>> OwnLinksForKindAsync(PanKind kind, IList<PanFileEntry> files)
        {
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();

            if (LinkRoutePolicy.ChannelOf(kind) == LinkChannel.QuarkLike)
            {
                var client = ClientForKind(kind);
                if (client == null)
                {
                    LogDetail("换链失败：当前没有可用的 " + PanUrlParser.DisplayNameOf(kind) + " 客户端");
                    return new List<DownloadLink>();
                }

                var targets = new List<LinkTarget>(files.Count);
                foreach (var f in files)
                    targets.Add(new LinkTarget { Fid = f.Fid, Token = f.Token ?? "", Name = f.Name ?? "" });
                return await LinkFetchGateway.FetchQuarkOwnAsync(client, targets).ConfigureAwait(false);
            }

            var provider = ProviderForKind(kind);
            if (provider == null)
            {
                LogDetail("换链失败：当前没有可用的 " + PanUrlParser.DisplayNameOf(kind) + " 会话");
                return new List<DownloadLink>();
            }
            var targets2 = new List<LinkTarget>(files.Count);
            foreach (var f in files)
                targets2.Add(new LinkTarget { Fid = f.Fid, Token = f.Token ?? "", Name = f.Name ?? "" });
            return await LinkFetchGateway.FetchProviderOwnAsync(provider, targets2).ConfigureAwait(false);
        }

        /// <summary>这条任务的账号和「现在登录的账号」是不是同一个 —— 只用来**解释**，不拦截。</summary>
        private string CheckItemAccountMismatch(DownloadItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.AccountKey))
                return "";

            string now = ComputeAccountTag((int)item.PanKind);
            if (string.IsNullOrEmpty(now))
                return "";
            if (string.Equals(now, item.AccountKey, StringComparison.Ordinal))
                return "";
            // 只比同类身份：dev:设备号 vs aid:账号id，比则误报。
            if (!GeZi.Core.Support.AccountIdentity.Comparable(now, item.AccountKey))
                return "";

            string panName = PanUrlParser.DisplayNameOf(item.PanKind);
            string shortKey = item.AccountKey.Length > 8 ? item.AccountKey.Substring(0, 8) + "…" : item.AccountKey;
            return "这条任务是用另一个 " + panName + " 账号（" + shortKey + "）创建的，当前主账号不是它。"
                + "换回原来的账号再继续即可，已下载的部分都在，不会重下。";
        }

        /// <summary>本地是否已存在「完整且无断点」的同名文件（应跳过重下，issue #59）。</summary>
        private bool IsCompleteLocalFile(string path, long expectedSize)
        {
            try
            {
                if (expectedSize <= 0 || string.IsNullOrEmpty(path)) return false;
                if (!File.Exists(path)) return false;
                // 有断点/分片/元数据残留就不算完成（预分配文件长度也是总长，不能只看长度）。
                string partsRoot = _settings != null && !string.IsNullOrWhiteSpace(_settings.PartsRoot)
                    ? _settings.PartsRoot : null;
                foreach (string p in PartsPaths.EnumeratePartialPaths(path, partsRoot))
                {
                    if (File.Exists(p) || Directory.Exists(p)) return false;
                }
                var fi = new FileInfo(path);
                return fi.Exists && fi.Length == expectedSize;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>该路径是否正被进行中任务或待续传记录占用。</summary>
        private bool IsPathBusy(string dest)
        {
            try
            {
                foreach (var t in _tasks)
                {
                    if (t == null || t.Job == null || string.IsNullOrEmpty(t.Job.Dest)) continue;
                    if (t.State == JobState.Completed || t.State == JobState.Failed || t.State == JobState.Cancelled) continue;
                    if (string.Equals(t.Job.Dest, dest, StringComparison.OrdinalIgnoreCase)) return true;
                }
                var pending = HistoryStore.GetPending();
                if (pending != null)
                {
                    foreach (var p in pending)
                    {
                        if (p != null && !string.IsNullOrEmpty(p.Dest)
                            && string.Equals(p.Dest, dest, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            }
            catch
            {
                // 查不到占用情况时按「不占用」处理，保持原有入队行为。
            }
            return false;
        }

        /// <summary>入队前决定落盘路径：断点文件还在 → 复用原路径续传（不生成 (1) 副本）；否则走唯一命名。
        /// 2026-12-26 第二十轮（用户：「容量下载保护这个功能太激烈了完全没有用，万一用户想下两遍呢」）：
        /// 不再跳过本地已存在的文件，允许重复下载（另存为 (1)/(2)…）。</summary>
        private string ResolveEnqueueDest(string destDir, string fileName, long size, ISet<string> takenDests)
        {
            string basePath = Path.Combine(destDir, PathUtil.SanitizeFileName(fileName));
            if (File.Exists(basePath + ".geziresume") && !IsPathBusy(basePath) && takenDests.Add(basePath))
            {
                LogDetail("发现断点文件，复用原路径续传：" + fileName);
                return basePath;
            }
            if (File.Exists(basePath) && !File.Exists(basePath + ".geziresume"))
            {
                try
                {
                    long localLen = new FileInfo(basePath).Length;
                    if (size > 0 && localLen != size)
                        LogDetail("同名文件大小不一致（本地 " + localLen + " 字节，网盘 " + size + " 字节）："
                            + fileName + "，另存为新文件");
                }
                catch
                {
                    // 读本地长度失败只影响提示，不影响入队。
                }
            }
            return PathUtil.UniquePath(basePath, takenDests);
        }

        private async Task StartDownloadAsync(List<ShareFileItem> selected,
            CancellationToken ct = default(CancellationToken), bool forceNoSave = false)
        {
            if (!IsLoggedInAny && _share.Provider == null)
            {
                // 🚨2026-10-26：原只记日志「请先登录」，
                RequireLogin("下载");
                return;
            }
            if (selected.Count == 0)
            {
                Log("没有选中任何文件");
                return;
            }

            // 说明分片落盘（用户问过引擎分片）。
            LogDetail("下载引擎：融合引擎（多连接并发写入，支持断点续传）");

            SetBusy(true);
            try
            {
                // 🚨点下载立亮灵动岛（2026-10-29）：
                SetIslandStage("正在统计文件…（已找到 0 个）");
                // 🚨归属须在await前快照。
                PanKind srcKind = DownloadPanKind;
                ct.ThrowIfCancellationRequested();
                // 🚨展开报「已找到几个」（2026-10-30）：
                int foundCount = 0;
                var files = await CollectFilesAsync(selected, "", 0, ct, () =>
                {
                    foundCount++;
                    // 每5个刷一次（原20），免像卡住。
                    if (foundCount % 5 == 1)
                        SetIslandStage("正在统计文件…（已找到 " + foundCount + " 个）");
                });
                if (files.Count == 0)
                {
                    Log("没有要下载的文件");
                    return;
                }
                LogDetail("共展开 " + files.Count + " 个文件，正在取直链…");

                // 原仅失败后记日志。
                try { NoticePanCapacityShortfall(srcKind, files); } catch { }

                // ---- 文件数只提醒（2026-10-26）----
                if (files.Count > ConfirmThreshold)
                {
                    // 软提醒；默认「否」，免回车放行。
                    var ans = AppDialog.Show(this,
                        string.Format(
                            "本次共展开 {0} 个文件，数量较多。\n\n" +
                            "确认要一次性全部加入下载队列吗？",
                            files.Count),
                        "确认下载", MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No);
                    if (ans != MessageBoxResult.Yes)
                    {
                        Log(string.Format("已取消（本次 {0} 个文件，用户未确认）", files.Count));
                        return;
                    }
                }

                ct.ThrowIfCancellationRequested();

                // 🚨2026-11-01：一次下载=一任务，ID唯一防同名并组。
                var taskGroup = MakeTaskGroup(selected);

                await QueueInChunksAsync(files, forceNoSave, srcKind, ct, taskGroup);
            }
            finally
            {
                SetBusy(false);
                // 2026-12-27：统计阶段是持续文案——取消/无文件/异常返回时必须撤掉，否则灵动岛永远不淡出。
                if (_islandStage != null && !_islandStageTransient)
                {
                    if (_islandJobs <= 0) HideIsland();
                    else SetIslandStage(null);
                }
            }
        }

        /// <summary>用**已取到的链接**直接建任务入队（不再重新取链）。</summary>
        private async Task StartDownloadFromItems(List<DownloadItem> items)
        {
            // 2026-12-05：策略入口取一次，批内勿再读_settings。
            DownloadPolicy policy = UiPolicy;
            // 🚨归属用DownloadPanKind。
            // 迅雷拿夸克0→256并发→503。
            PanKind srcKind = DownloadPanKind;
            var alloc = AllocateThreads(items.Select(i => i.Size).ToList(), srcKind);
            var jobs = new List<DownloadJob>();
            // 同批可同名video.mp4；两dest未落盘→同路径→第二个被丢。
            var takenDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int skippedExisting = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (string.IsNullOrEmpty(it.Url)) continue;
                string destDir = Path.Combine(EffectiveOutDir(), it.RelDir ?? "");
                try { Directory.CreateDirectory(destDir); }
                catch (Exception ex) { Log("创建下载目录失败: " + destDir + " — " + ex.Message); continue; }

                // 2026-12-22（issue #59）：已完整存在→跳过；断点还在→复用原路径；否则唯一命名。
                string dest = ResolveEnqueueDest(destDir, it.Name, it.Size, takenDests);
                if (dest == null) { skippedExisting++; continue; }
                var item = it;
                jobs.Add(new DownloadJob
                {
                    Name = item.Name, Url = item.Url, Dest = dest,
                    // 2026-12-22（issue #44）：列表大小存进任务，收尾与直链长度交叉比对防预览流假完成。
                    ExpectedSize = item.Size,
                    // 2026-12-21：限速/恢复这类状态变化走灵动岛提示，让用户明确感知（不让他以为是 bug）。
                    Notice = msg => RunOnUi(() => ShowIslandNotice(msg)),
                    // 降速自愈随换链；关则仅失效换。
                    EnableSpeedHeal = _settings.AltLinks > 1,
                    // 链龄起点：排队久则开跑前换链。
                    UrlIssuedUtc = DateTime.UtcNow,
                    // T71：链声明过期（夸克/UC300秒、阿里4小时、迅雷随分享）。免固定TTL。
                    UrlExpiresUnix = LinkQuality.ExpiresUnix(item.Url),
                    // 非夸克盘签名直链，不带夸克Cookie。
                    Cookie = string.IsNullOrEmpty(item.GuestCookie) ? DownloadCookie : item.GuestCookie,
                    // 🚨2026-11-22：续期后下载用新Cookie（__puus约3小时），否则换链成功仍401。
                    CookieProvider = () =>
                    {
                        string live = LiveCookieFor(srcKind, item.AccountKey);
                        return !string.IsNullOrEmpty(live) ? live : item.GuestCookie;
                    },
                    Referer = OwnDownloadReferer,
                    UserAgent = OwnDownloadUserAgent,
                    Origin = OwnDownloadOrigin,
                    UseOpenSsl = OwnDownloadUseOpenSsl,
                    UseH2 = GeZi.DownloadEngine.Models.H2Switch.Enabled,
                    // 按任务来源限流；迅雷32条即503，按夸克不限必败。
                    MaxParallelCount = ThreadsFor(srcKind),
                    // 全场总速上限（0=不限）。
                    MaxTotalSpeedBytes = TotalSpeedCapBytes,
                    // 慢链下限按网盘（SlowFloorFor）：阿里/UC配额低。
                    SlowFloorBps = SlowFloorFor(srcKind),
                    // 2026-11-05：数据面补客户端头。
                    PanKind = (int)srcKind,
                    // 🚨2026-11-14：快速校验（默认关）。true=全量；false=覆盖+长度。
                    StrictVerify = policy.StrictVerify,
                    ExtraHeaders = DownloadExtraHeadersFor(srcKind),
                    Threads = CapThreadsByLink(i < alloc.Length ? alloc[i] : ThreadsFor(srcKind), item.MaxConnections),
                    MaxConnections = item.MaxConnections,
                    Md5 = item.Md5, Sha1 = item.Sha1, Sha256 = item.Sha256,
                    // 写入方式取设置页全局值。
                    PartsRoot = string.IsNullOrWhiteSpace(policy.PartsRoot) ? null : policy.PartsRoot,
                    // 2026-11-04：源指纹写入.geziresume，防换源串进度。
                    SourceKey = BuildSourceKey(item.Size, (int)srcKind, item.Fid),
                    LinkRefresher = ct => RefreshLinkAsync(item, ct),
                    AlternateUrls = await ResolveAlternateUrlsAsync(item, CancellationToken.None).ConfigureAwait(true),
                    AlternateUrlsRefresher = c => ResolveAlternateUrlsAsync(item, c),
                    // 免转存→续传无新链，勿承诺可续。
                    ResumeCannotRefresh = item.FromShare,
                    Pending = new PendingInfo
                    {
                        PwdId = _share.PwdId, Stoken = _share.Stoken, Passcode = item.Passcode,
                        Fid = item.Fid, Token = item.Token, FromShare = item.FromShare,
                        // 🚨2026-11-03：链接+fid入续传。
                        ShareUrl = item.ShareUrl ?? _share.ShareUrl,
                        SavedFid = item.SavedFid,
                        RelDir = item.RelDir ?? "", Dest = dest, Size = item.Size,
                        Md5 = item.Md5, Sha1 = item.Sha1, Sha256 = item.Sha256,
                        // 重解析上下文（换stoken）。
                        StartFid = item.StartFid, ShareRelDir = item.ShareRelDir,
                        // 来源网盘（0=夸克）。
                        PanKind = (int)srcKind,
                        // 🚨2026-11-14：另记账号；仅kind会取旧账号文件。
                        AccountTag = ComputeAccountTag((int)srcKind),
                    },
                });
                // 终态靠dest反查转存副本。
                TrackItemForDest(dest, item);
            }
            if (skippedExisting > 0)
                Log("已跳过 " + skippedExisting + " 个本地已完整存在的文件。");
            if (jobs.Count == 0) { Log("没有可下载的条目。"); return; }

            LogAllocation(alloc);
            // 「下载这些文件」亦一任务一组；无ShareFileItem，用RelDir顶层名。
            var taskGroup = MakeTaskGroupFromItems(items);
            // 一次性加，免反复重排。
            var reuseRows = new List<TaskItem>(jobs.Count);
            foreach (var job in jobs)
                reuseRows.Add(new TaskItem(job, job.Name,
                    taskGroup != null ? taskGroup.Id : null,
                    taskGroup != null ? taskGroup.Name : null));
            AddTaskRows(reuseRows);
            Log("已加入下载队列: " + jobs.Count + " 个文件（复用已取链接）");
            // 用灵动岛（2026-10-26）。
            ShowIsland(jobs.Count, SumJobBytes(jobs));
            RunJobs(jobs);
        }

        /// <summary>顺次取链 + 顺次下载。</summary>
        private async Task QueueInChunksAsync(List<ShareFileItem> files, bool forceNoSave,
            PanKind srcKind, CancellationToken ct, TaskGroupRef taskGroup = null)
        {
            // 🚨首块8个：2000文件时先开下。
            const int ChunkSize = 30;
            const int FirstChunkSize = 8;
            var chunks = new List<List<ShareFileItem>>();
            int pos = 0;
            if (files.Count > 0)
            {
                int first = Math.Min(FirstChunkSize, files.Count);
                chunks.Add(files.Take(first).ToList());
                pos = first;
            }
            for (; pos < files.Count; pos += ChunkSize)
                chunks.Add(files.Skip(pos).Take(ChunkSize).ToList());

            var chain = new ChainRun(chunks.Count, files.Count);
            var takenDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int queued = 0;
            // 🚨取链走完否；仅取消/异常才finally补收。
            bool loopCompleted = false;

            // 🚨立亮灵动岛。
            SetIslandChainProgress(0, files.Count);

            // 🚨抑制pending落盘（每块改_tasks.Count）。
            _pendingSuppress++;
            try
            {
                // 🚨水位驱动（2026-10-31）；首块不等。
                ResetQueueWatermark();

                for (int ci = 0; ci < chunks.Count; ci++)
                {
                    ct.ThrowIfCancellationRequested();
                    var chunk = chunks[ci];

                    if (ci > 0)
                        await WaitForWatermarkAsync(ct);

                    ct.ThrowIfCancellationRequested();

                    List<DownloadItem> items;
                    try
                    {
                        items = await GetDownloadItemsAsync(chunk, ct, forceNoSave);
                    }
                    catch (CapacityDowngradeException) when (!forceNoSave)
                    {
                        // 容量不足⇒余下免转存。
                        Log("网盘空间不足，后续文件改为免转存直接下载。");
                        forceNoSave = true;
                        items = await GetDownloadItemsAsync(chunk, ct, true);
                    }

                    var jobs = await BuildJobs(items, srcKind, ct, takenDests).ConfigureAwait(true);
                    if (jobs.Count == 0)
                    {
                        chain.SkipChunk();
                        continue;
                    }

                    // 整块一次加：30条仅1次刷新（AddTaskRows）。
                    var newRows = new List<TaskItem>(jobs.Count);
                    foreach (var job in jobs)
                        newRows.Add(new TaskItem(job, job.Name,
                            taskGroup != null ? taskGroup.Id : null,
                            taskGroup != null ? taskGroup.Name : null));
                    AddTaskRows(newRows);
                    chain.AllJobs.AddRange(jobs);
                    queued += jobs.Count;

                    if (chunks.Count > 1)
                        Log("已加入下载队列: " + jobs.Count + " 个文件（累计 " + queued + "/" + files.Count + "）");
                    else
                        Log("已加入下载队列: " + jobs.Count + " 个文件");

                    // 累加入队数并刷进度
                    ShowIsland(jobs.Count, SumJobBytes(jobs));
                    SetIslandChainProgress(queued, files.Count);

                    chain.ChunkStarted();
                    _ = RunJobsCoreAsync(jobs, chain);
                }
                loopCompleted = true;
            }
            finally
            {
                // 解除抑制并强制落盘。
                _pendingSuppress--;
                if (_pendingSuppress <= 0)
                {
                    _pendingSuppress = 0;
                    _pendingSkipped = 0;
                    _pendingLightSig = -1;   // 让指纹失效，保证下面这次一定真落盘
                    SyncPending();
                }
                // 取链毕→撤灵动岛进度。
                ClearIslandChainProgress();
                // 仅取消/异常作废余块；无块在跑则收尾。
                if (!loopCompleted && chain.AbortRemaining())
                    await FinishBatchAsync(chain.AllJobs).ConfigureAwait(true);
            }

            if (queued == 0)
            {
                // 🚨文案按网盘：阿里/迅雷须转存；夸克/UC可免转存。
                bool canFree = LinkRoutePolicy.SupportsNoSaveDirectLink(srcKind);
                Log(canFree
                    ? "没有取得直链（分享者可能关闭直链或游客额度限制）"
                    : "没有取得直链（" + PanUrlParser.DisplayNameOf(srcKind)
                      + " 需要先转存到自己网盘才能下载，请确认该网盘已登录且空间充足）");
            }
            else
            {
                LogDetail("取链完成：共 " + queued + " 个文件已加入队列。");
            }
        }

        /// <summary>免转存取链：先用手头的（可能已过期的）stoken / share_fid_token 试一次； 失败就**自动重解析分享** —— 重新申请 stoken、沿 ShareRelDir 逐级展开定位 目标文件拿到新的 …</summary>
        /// <param name="client">取链用的客户端（续传路径可能是局部 client，不能假设是 _panAccount.Client）。</param>
        /// <summary>取一个分享内文件的直链（UI 侧包装）。</summary>
        /// <returns>直链；彻底失败返回 null（调用方按原逻辑提示"需重新解析分享"）。</returns>
        private async Task<string> GetShareLinkWithReResolveAsync(
            QuarkClient client, string fid, string token, string pwdId, string stoken,
            string passcode, string startFid, string shareRelDir,
            Action<string, string> onReResolved, CancellationToken ct)
        {
            if (client == null || string.IsNullOrEmpty(fid) || string.IsNullOrEmpty(pwdId))
                return null;

            var res = await client.ResolveShareLinkAsync(
                fid, token, pwdId, stoken, passcode, startFid, shareRelDir,
                onReResolved, LogDetail, ct).ConfigureAwait(false);

            if (res == null || res.Url == null)
            {
                // 重解析成功但取链仍败→null（已写回）。
                if (res != null && !res.ReResolved)
                    LogDetail("分享直链获取失败，自动重新解析分享也没有成功（分享可能已被取消、删除或改了提取码）。");
                return null;
            }

            if (res.ReResolved)
                LogDetail("分享凭证已过期，已自动重新解析分享并拿到新直链。");
            return res.Url;
        }

        /// <summary>2026-12-26：用户要求 115 默认 32 线程、不要按直链 c 参数限制并发（用户判断 403 是代理问题）。</summary>
        private static int CapThreadsByLink(int threads, int maxConnections)
        {
            if (threads < 1) threads = 1;
            return threads;
        }
    }
}

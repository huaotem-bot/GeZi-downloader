// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// MainWindow partial（2026-10-24拆分）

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

        /// <summary>当前浏览目录在分享内的完整相对路径（相对分享进入点 _share.StartFid）。</summary>
        private string CurrentShareRelDir()
        {
            var segs = new List<string>();
            foreach (var s in _pathList)
                if (!string.IsNullOrEmpty(s))
                    segs.Add(s);
            return segs.Count == 0 ? "" : Path.Combine(segs.ToArray());
        }

        private async Task<List<DownloadItem>> DriveGetItemsAsync(List<ShareFileItem> files,
            CancellationToken ct = default(CancellationToken))
        {
            ct.ThrowIfCancellationRequested();
            // 🚨「我的网盘」归当前登录账号。
            PanKind driveKind = _panAccount.ActiveKind;
            var targets = files.Select(f => new LinkTarget { Fid = f.Fid, Name = f.Name, Token = f.Token ?? "", Size = f.Size }).ToList();
            var urlOf = await FetchUrlsWithRetryAsync(targets, fromShare: false, ct: ct);
            var items = new List<DownloadItem>();
            foreach (var f in files)
            {
                DownloadLink link;
                if (urlOf.TryGetValue(f.Fid, out link))
                {
                    var item = new DownloadItem
                    {
                        Name = f.Name, Size = f.Size, Url = link.DownloadUrl, RelDir = f.RelDir,
                        Md5 = link.Md5, Sha1 = link.Sha1, Sha256 = link.Sha256,
                        Fid = f.Fid, Token = f.Token, FromShare = false,
                        GuestCookie = link.GuestCookie,
                        MaxConnections = link.MaxConnections,
                        StoredKind = driveKind,
                        // 🚨2026-11-22换链用任务上下文（DownloadItem.PanKind）。
                        PanKind = driveKind,
                        AccountKey = ComputeAccountTag((int)driveKind),
                    };
                    // ⚠️须NoteStored落盘，勿item.AddStored。
                    NoteStored(item, driveKind, link.StoredId);
                    items.Add(item);
                }
                else
                    LogDetail("无直链: " + f.Name);
            }
            return items;
        }

        /// <summary>转存后校验：等文件异步落盘，过滤不在目标目录里的 fid（对应原版 _resolve_saved_fids）。</summary>
        private async Task<List<string>> ResolveSavedFidsAsync(string toFid, List<string> fids)
        {
            // 🚨须TransitClient（分享家），非_panAccount.Client。
            QuarkClient cli = TransitClient;
            if (cli == null)
                return fids;

            int[] delays = { 0, 1000, 1500, 2000, 2500, 3000 };
            for (int round = 0; round < delays.Length; round++)
            {
                if (round > 0)
                    await Task.Delay(delays[round]);
                try
                {
                    var items = await cli.ListDirAsync(toFid, 1);
                    var existing = new HashSet<string>(items.Select(it => it.Fid));
                    if (fids.All(f => existing.Contains(f)))
                        return fids;
                }
                catch
                {
                    // 列目录仅确认转存；全败返原fids。
                }
            }
            return fids;
        }

        private async Task<string> EnsureFolderAsync(string name)
        {
            string path = "/" + name;
            try
            {
                // 🚨用TransitClient；勿_panAccount.Client/OwnIsQuarkLike。
                QuarkClient cli = TransitClient;
                if (cli == null)
                    return null;

                // 缓存命中即返：PathFidAsync往返0.5~1秒。
                string owner = cli.CookieStr ?? "";
                if (!string.IsNullOrEmpty(_share.TransitFolderFid) && _share.TransitFolderOwner == owner)
                    return _share.TransitFolderFid;

                string fid = await cli.PathFidAsync(path);
                if (string.IsNullOrEmpty(fid))
                    fid = await cli.MkdirAsync(path);

                if (!string.IsNullOrEmpty(fid))
                {
                    _share.TransitFolderFid = fid;
                    _share.TransitFolderOwner = owner;
                }
                return fid;
            }
            catch (Exception ex)
            {
                LogDetail("中转文件夹处理失败: " + ex.Message);
                return null;
            }
        }

        private async Task CleanupTransferredAsync()
        {
            List<string> records;
            lock (_cleanupLock)
            {
                if (_pendingCleanupFids.Count == 0)
                    return;
                records = new List<string>(_pendingCleanupFids);
                _pendingCleanupFids.Clear();
            }
            if (!_settings.AutoClean)
            {
                LogDetail("已保留网盘转存文件 " + records.Count + " 个（可在设置里关闭自动清理）");
                return;
            }

            // 2026-12-20：按**归属网盘**分组清理。记录形如 "kind|fid"；
            var byKind = new Dictionary<PanKind, List<string>>();
            foreach (var rec in records)
            {
                int sep = rec.IndexOf('|');
                PanKind kind = _panAccount.ActiveKind;
                string fid = rec;
                if (sep > 0)
                {
                    int k;
                    if (int.TryParse(rec.Substring(0, sep), out k) && Enum.IsDefined(typeof(PanKind), k))
                        kind = (PanKind)k;
                    fid = rec.Substring(sep + 1);
                }
                if (string.IsNullOrEmpty(fid))
                    continue;
                List<string> list;
                if (!byKind.TryGetValue(kind, out list))
                {
                    list = new List<string>();
                    byKind[kind] = list;
                }
                list.Add(fid);
            }

            var retry = new List<string>();
            foreach (var kv in byKind)
            {
                try
                {
                    QuarkClient client = ClientForKind(kv.Key);
                    if (client == null)
                    {
                        // 没登录就留着，下次登录后再试；不能静默丢。
                        LogDetail("转存文件暂未清理（" + PanUrlParser.DisplayNameOf(kv.Key) + " 当前没有可用登录态）");
                        foreach (var f in kv.Value) retry.Add((int)kv.Key + "|" + f);
                        continue;
                    }
                    await client.DeleteAsync(kv.Value);
                    await client.PurgeRecycleAsync(kv.Value);
                    LogDetail("已清理网盘转存文件 " + kv.Value.Count + " 个（"
                        + PanUrlParser.DisplayNameOf(kv.Key) + "）");
                }
                catch (Exception ex)
                {
                    LogDetail("清理转存文件失败（不影响下载）: " + ex.Message);
                }
            }
            if (retry.Count > 0)
            {
                lock (_cleanupLock)
                    _pendingCleanupFids.AddRange(retry);
            }
        }

        /// <summary>没有活任务时清空迅雷中转文件夹里的历史副本。</summary>
        private async Task SweepXunleiTempFolderAsync()
        {
            try
            {
                if (HasLiveTaskRows())
                    return;
                var xunlei = ResolveProviderForCleanup(PanKind.Xunlei) as GeZi.Providers.Xunlei.XunleiClient;
                if (xunlei == null)
                    return;
                int n = await xunlei.PurgeTempFolderAsync().ConfigureAwait(true);
                if (n > 0)
                    LogDetail("已清理迅雷中转文件夹里的 " + n + " 个历史副本");
            }
            catch (Exception ex)
            {
                LogDetail("清理迅雷中转文件夹失败：" + ex.Message);
            }
        }

        /// <summary>旧版把临时转存文件夹命名为 GeZi临时转存_&lt;guid&gt;；启动且无活任务时清掉这些遗留目录。</summary>
        private async Task SweepLegacyTempFoldersAsync()
        {
            if (HasLiveTaskRows())
                return;
            PanKind[] kinds = { PanKind.C139, PanKind.Tianyi, PanKind.PikPak, PanKind.Pan115 };
            foreach (PanKind kind in kinds)
            {
                try
                {
                    var cleaner = ResolveProviderForCleanup(kind) as GeZi.Core.Api.IPanLegacyTempCleaner;
                    if (cleaner == null)
                        continue;
                    int n = await cleaner.PurgeLegacyTempFoldersAsync().ConfigureAwait(true);
                    if (n > 0)
                        LogDetail("已清理" + PanUrlParser.DisplayNameOf(kind) + "旧版临时转存文件夹 " + n + " 个");
                }
                catch (Exception ex)
                {
                    LogDetail("清理旧版临时转存文件夹失败（" + PanUrlParser.DisplayNameOf(kind) + "）：" + ex.Message);
                }
            }
        }

        /// <summary>任务列表里是否还有活任务（下载中 / 排队 / 暂停 / 取消中）。</summary>
        private bool HasLiveTaskRows()
        {
            try
            {
                return _tasks.Any(t => t != null && (
                    t.State == JobState.Downloading || t.State == JobState.Queued
                    || t.State == JobState.Paused || t.State == JobState.Cancelling));
            }
            catch
            {
                // 列表遍历失败时保守拦一下，宁可多问一句也不误关正在写的文件。
                return _batchRunning;
            }
        }

        /// <summary>复查「保活」：有任务在**活跃地**下载就阻止系统空闲睡眠，否则释放。</summary>
        private void RefreshSleepGuard()
        {
            try
            {
                var now = DateTime.UtcNow;
                var staleAfter = TimeSpan.FromMinutes(SleepGuardStaleMinutes);

                bool active = _tasks.Any(t =>
                    (t.State == JobState.Downloading || t.State == JobState.Queued)
                    && (!string.IsNullOrEmpty(t.Phase) || (now - t.LastProgressUtc) < staleAfter));

                SleepGuard.Set(active);
            }
            catch { /* 保活失败绝不能影响下载本身 */ }
        }

        /// <summary>停滞指示灯：给「正在下载但有一阵没进展」的行补一次速度刷新。</summary>
        /// <remarks>
        /// 引擎没有字节就不再抛进度帧，绑定收不到通知就不会重读 <see cref="TaskItem.SpeedText"/>，
        /// 屏幕上那个速度会一直冻在最后一帧。这里每秒戳一次，让它有机会求值。
        /// 阈值取 3 秒而不是 5 秒：这里只决定「要不要去问一次」，真正判定停滞的仍是
        /// <see cref="TaskItem.SpeedText"/>（5 秒）。早一点问，界面就能在整 5 秒那一刻
        /// 准时变成 0 B/s，而不是多等一个节拍。
        /// </remarks>
        private void RefreshStallIndicators()
        {
            try
            {
                if (_tasks.Count == 0)
                    return;

                var now = DateTime.UtcNow;
                foreach (var t in _tasks)
                {
                    if (t.State != JobState.Downloading)
                        continue;
                    // 无网络字节，勿闪0 B/s。
                    if (string.IsNullOrEmpty(t.Phase) && (now - t.LastProgressUtc).TotalSeconds >= 3)
                        t.RefreshSpeedText();
                }
            }
            catch { /* 指示灯坏了也不能影响下载本身 */ }
        }

        /// <summary>取路径占用的字节数（目录递归求和）；拿不到就返回 0（只用于日志）。</summary>
        private static long PathSizeSafe(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                if (Directory.Exists(path))
                {
                    long sum = 0;
                    foreach (string f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    {
                        try { sum += new FileInfo(f).Length; } catch { /* 单个文件读不到大小就跳过不计，求和只用于日志里的体积估算，不影响删除或续传决策。 */ }
                    }
                    return sum;
                }
            }
            catch
            {
                // 读不到返0，仅日志用。
            }
            return 0;
        }

        private void DeleteLocalFiles(string dest, string name)
        {
            // 🚨🚨2026-11-06.geziresume残留真因：
            int deleted = 0, delayed = 0;
            var failed = new List<string>();
            int cleanRounds = 0;
            const int Rounds = 20;
            for (int attempt = 0; attempt < Rounds; attempt++)
            {
                if (attempt > 0) Thread.Sleep(250);
                deleted = 0;
                delayed = 0;
                failed = new List<string>();
                DeleteRound(dest, out deleted, out delayed, failed);

                bool gone = !File.Exists(dest) && !File.Exists(dest + ".geziresume");
                if (gone && failed.Count == 0 && delayed == 0)
                {
                    cleanRounds++;
                    if (cleanRounds >= 2) break;   // 连续两轮干净才算真删掉
                }
                else
                {
                    cleanRounds = 0;
                }
            }

            // 收尾再删一次（防写回）；幂等，File.Delete不抛。
            try { if (File.Exists(dest + ".geziresume")) File.Delete(dest + ".geziresume"); }
            catch
            {
                // 收尾补删幂等；删不掉仅残留续传文件。
            }

            // 日志一行（用户要求）；出错再说明。
            if (failed.Count == 0 && delayed == 0)
            {
                LogFromWorker("已成功删除本地文件「" + name + "」");
            }
            else
            {
                LogFromWorker(string.Format("已删除本地文件「{0}」{1}{2}",
                    name,
                    delayed > 0 ? "（" + delayed + " 项正被占用，已登记为重启后删除）" : "",
                    failed.Count > 0 ? "，" + failed.Count + " 项失败：" + string.Join("；", failed) : ""));
            }
        }

        /// <summary>把用户手输的目录规范化：去空白/去首尾引号，并统一分隔符。</summary>
        private static string NormalizeDir(string dir)
        {
            dir = (dir ?? "").Trim().Trim('"').Trim();
            if (dir.Length == 0) return "";
            try { return Path.GetFullPath(dir); } catch { return dir; }
        }

        /// <summary>「打开」：交给**系统默认程序**处理。</summary>
        internal void OnOpenTaskFile(object sender, RoutedEventArgs e)
        {
            var item = (sender as System.Windows.Controls.Button)?.Tag as TaskItem
                       ?? TaskFromMenu(sender);
            if (item != null)
                OpenTaskFileCore(item);
        }

    /// <summary>用 GeZi 自己的播放窗口打开（引擎是 libvlc，画面渲进我们的窗口）。</summary>
    /// <param name="target">播放源：本地文件路径，或边下边看的本地代理 URL。</param>
    /// <param name="dest">本地文件路径（取文件名做窗口标题）。</param>
    private bool TryOpenEmbeddedPlayer(string target, string dest, TaskItem item = null)
    {
        if (!LibVlc.Available)
            return false;

        try
        {
            string title = string.Empty;
            try { title = System.IO.Path.GetFileName(dest); } catch { }
            if (string.IsNullOrEmpty(title))
                title = "鸽子下载 · 播放";

            // 音量沿用上次；关窗写盘。
            int volume = _settings != null && _settings.PlayerVolumeSet ? _settings.PlayerVolume : 80;

            var win = new PlayerWindow(title, target, LogDetail, volume, saved =>
            {
                if (_settings == null)
                    return;
                _settings.PlayerVolume = saved;
                _settings.PlayerVolumeSet = true;
                try { SettingsStore.Save(_settings); } catch { }
            }, item);
            // CenterOwner须设Owner，否则默认位置。
            try { win.Owner = this; } catch { }

            win.Show();
            return true;
        }
        catch (Exception ex)
        {
            LogDetail("内嵌播放窗口没起来，退回外部播放器：" + ex.Message);
            return false;
        }
    }

        private void OpenTaskFileCore(TaskItem item)
        {
            string dest = item?.Job?.Dest;
            if (string.IsNullOrEmpty(dest)) return;

            if (!System.IO.File.Exists(dest))
            {
                Log("文件还没写盘，暂时打不开：" + dest);
                return;
            }

            // 软件内不能播，目录可播。
            long curSize = 0;
            try { curSize = new System.IO.FileInfo(dest).Length; } catch { /* 读不到长度就按 0 处理，走下面「文件还没下到能播放的部分」提示；File.Exists 刚检查过，用户稍后重试即可，不会误删文件。 */ }
            if (curSize <= 0)
            {
                Log("这个文件目前是 0 字节，还没到能播放的程度：" + dest);
                AppDialog.Show(this,
                    "文件还没下到能播放的部分，所以现在打不开。\n"
                    + "等进度涨起来再点「播放」就可以了。",
                    "暂时还播不了",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
                return;
            }

            // MP4 moov常在尾（未faststart），须读尾。
            if (item.State != JobState.Completed)
            {
                // 🚨用已下载字节数（2026-10-24）。
                long doneBytes = item.Done;
                if (doneBytes <= 0) doneBytes = curSize;

                // 🚨2026-11-06原「预分配完整」；2026-11-22改自动。
                bool sequentialMode = IsSequentialStorageFor(item);
                string sizeNote = sequentialMode
                    ? "文件按顺序写入，长度会随下载逐步增长。"
                    : "文件已预分配成完整大小（长度不等于已下进度）。";
                // 🚨2026-11-07顺序写跳过moov；索引在尾须下完才播。
                string playNote = sequentialMode
                    ? "顺序写为保证进度真实，不做索引预写入；若视频索引在文件末尾，需等全部下完才能播放。"
                    : "若视频索引（moov）在文件末尾，需要等它被优先写入后才能播 —— 这属于正常现象，稍等再试即可。";
                Log(string.Format(
                    "提示: 该文件还没下完（当前已下 {0} / {1}）。{2}{3}",
                    Util.FormatSize(doneBytes), Util.FormatSize(item.Total), sizeNote, playNote));

                // 播放位置之后优先。
                try
                {
                    // 预分配后curSize=总长，窗口落末尾。
                    // 🚨2026-12-13「跟随第一空洞」：原[已下载,+64MB)落中间，顺序读开头洞无优先级⇒只播几秒；现补播放位置后首洞。
                    bool follow = _scheduler != null && _scheduler.SetPlaybackFollow(dest, 0);
                    bool ok = follow
                              || (_scheduler != null
                                  && _scheduler.SetPlaybackPriority(dest, doneBytes, 64L * 1024 * 1024));
                    if (follow)
                    {
                        // 2026-12-20：细节并入开窗那一行日志，这里不再逐条记。

                        // 🚨2026-12-13：仅跟洞不够——播放器先解容器，头尾索引在慢链上等几十秒；此处各换直链，不改分片/丢字节。
                        try
                        {
                            if (_scheduler != null)
                            {
                                _scheduler.NudgeChunkAt(dest, 0);
                                if (item.Total > 0)
                                    _scheduler.NudgeChunkAt(dest, item.Total - 1);
                            }
                        }
                        catch { }

                        // 2026-12-21 起播预取：头部 4MB + 尾部 1MB 直接并行补，不等播放器来要。
                        // 日志证据：起播 60 秒里，头部 0–1MB 是靠救援一块块补出来的。
                        try
                        {
                            if (_scheduler != null && item.Total > 0)
                            {
                                long headTo = Math.Min(4L * 1024 * 1024 - 1, item.Total - 1);
                                _scheduler.RescueRange(dest, 0, headTo);
                                long tailFrom = Math.Max(0, item.Total - 1024 * 1024);
                                if (tailFrom > headTo)
                                    _scheduler.RescueRange(dest, tailFrom, item.Total - 1);
                            }
                        }
                        catch { }
                    }
                    else if (ok)
                    {
                        // 2026-12-20：细节并入开窗那一行日志。
                    }
                }
                catch (Exception ex) { Log("设置播放优先级失败: " + ex.Message); }

                // 2026-12-20（起播优化）：起播即把尾部索引区登记为独立优先（不挪播放锚点），
                // 不等播放器探测来拽 —— MP4 的 moov / MKV 的 Cues 常在文件尾。
                try
                {
                    if (_scheduler != null && item.Total > 0)
                    {
                        long tailStart = Math.Max(0,
                            item.Total - GeZi.Core.Support.PlaybackRange.TailWindowBytes);
                        _scheduler.PointIndexAt(dest, tailStart, item.Total - 1);
                    }
                }
                catch (Exception ex) { LogDetail("登记索引区优先失败（不影响播放）：" + ex.Message); }

                // 已下数据须真在盘；合并写留内存，只读句柄读不到⇒播几秒即卡、重启可续。
                try
                {
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            bool flushed = _scheduler != null
                                && _scheduler.FlushForPlayback(dest, 1500);
                            if (!flushed)
                                LogDetail("边下边看：后台刷盘未完成或超时，数据仍在继续写盘。");
                        }
                        catch (Exception flushEx)
                        {
                            LogDetail("边下边看：后台刷盘失败（不影响播放）：" + flushEx.Message);
                        }
                    });
                }
                catch (Exception ex) { Log("边下边看刷盘失败（不影响播放）: " + ex.Message); }
            }

            // 🚨2026-12-13（F方案）：未下完优先本地流代理；播放器读本地HTTP，未下处缓冲等待；未探测到则按路径开。
            if (item.State != JobState.Completed)
            {
                try
                {
                    string playbackUrl = LocalPlaybackServer.Register(
                        dest,
                        (from, to) =>
                        {
                            long prefix;
                            if (_scheduler == null || !_scheduler.TryGetContiguousPrefix(dest, out prefix))
                                return true;   // 任务已不在下载（完成/取消）→ 不再拦，交给播放器
                            // 🚨2026-12-13：原判据to<连续前缀，MKV/MP4必跳末尾读索引⇒死等60秒；改按分片：满片可读，仅空洞等。
                            return _scheduler.IsRangeDownloaded(dest, from, to);
                        },
                        // 立即返回，勿死等8MB。
                        (from) => _scheduler == null ? long.MaxValue : _scheduler.ReadableEndFrom(dest, from, 8L * 1024 * 1024),
                        () => item.State == JobState.Completed,                        (from, to) =>
                        {
                            // 该片提队首（只挪锚点）。
                            try
                            {
                                if (_scheduler != null)
                                    _scheduler.PointPlaybackAt(dest, from);
                            }
                            catch { }
                        },
                        (offset) =>
                        {
                            // 久等无数据：该片换直链。
                            try
                            {
                                if (_scheduler != null)
                                    _scheduler.NudgeChunkAt(dest, offset);
                            }
                            catch { }
                        },
                        LogDetail,
                        (from, to) =>
                        {
                            // 探测/索引请求：登记索引优先（不挪播放锚点）。
                            try
                            {
                                if (_scheduler != null)
                                    _scheduler.PointIndexAt(dest, from, to);
                            }
                            catch { }
                        },
                        (timeoutMs) =>
                        {
                            // 等待时顺手刷盘，让「可读」与「在盘」口径一致。
                            try
                            {
                                if (_scheduler != null)
                                    _scheduler.FlushForPlayback(dest, timeoutMs);
                            }
                            catch { }
                        },
                        (from, to) =>
                        {
                            // 索引/探测小区间等满 1 秒：并行补齐这一小段（救援通道）。
                            try
                            {
                                if (_scheduler != null)
                                    _scheduler.RescueRange(dest, from, to);
                            }
                            catch { }
                        },
                        (from, to) =>
                        {
                            // 播放器已经读走这一段：记进消费账本，回看时优先补齐（2026-12-21）。
                            try
                            {
                                if (_scheduler != null)
                                    _scheduler.MarkPlaybackConsumed(dest, from, to);
                            }
                            catch { }
                        });

                    if (!string.IsNullOrEmpty(playbackUrl))
                    {
                        // 优先GeZi播放窗（libvlc），缺则外部VLC。
                        if (TryOpenEmbeddedPlayer(playbackUrl, dest, item))
                        {
                            Log("边下边看已打开。");
                            return;
                        }

                        if (ShellLaunch.OpenUrlInPlayer(playbackUrl))
                        {
                            Log("边下边看：已通过本地代理打开（外部播放器）。");
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogDetail("本地播放代理没起来，退回按文件打开：" + ex.Message);
                }
            }

            if (TryOpenEmbeddedPlayer(dest, dest, item))
                return;

            // 2026-12-20（用户）：没有 VLC 时不回退到系统默认播放器 —— 没下完的文件
            // 系统播放器打开只会花屏或报错，还会把「找不到文件」的锅甩给用户。
            if (PlayerLocator.Find() == null && !LibVlc.Available)
            {
                Log("未检测到 VLC，边下边看不可用：" + dest);
                AppDialog.Show(this,
                    "边下边看需要安装 VLC。装好后重新点播放即可，没下完也能看已缓存的部分。",
                    "未检测到 VLC",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
                return;
            }

            try
            {
                // GeZi不可：Process.Start重载默认走
                if (!ShellLaunch.OpenFile(dest))
                {
                    Log("打开失败（文件当前 " + Util.FormatSize(curSize) + "），请手动到下载目录查看：" + dest);
                    AppDialog.Show(this,
                        "无法打开文件，请手动到下载目录查看。\n\n" + dest,
                        "需要手动打开",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Information);
                }
            }
            catch (Exception ex) { Log("打开失败: " + ex.Message); }
        }

        /// <summary>「定位」：在资源管理器中**选中**该文件；还没写盘就打开所在目录。</summary>
        internal void OnLocateTaskFile(object sender, RoutedEventArgs e)
        {
            var item = (sender as System.Windows.Controls.Button)?.Tag as TaskItem
                       ?? TaskFromMenu(sender);
            string dest = item?.Job?.Dest;
            if (string.IsNullOrEmpty(dest)) return;

            // 走Shell API，勿Process.Start。
            string why;
            if (ShellReveal.Reveal(dest, out why))
                return;

            string reason = string.IsNullOrEmpty(why) ? "未知原因" : why;
            Log("定位失败：" + reason + "（" + dest + "）");

            // 路径入剪贴板，可Ctrl+V。
            bool copied = TryCopyToClipboard(dest);

            // 权限不足属低完整性进程限制，须说明绕法。
            bool denied = reason.IndexOf("权限", StringComparison.Ordinal) >= 0
                          || reason.IndexOf("拒绝", StringComparison.Ordinal) >= 0;
            string tip = denied
                ? "这是 Windows 的权限限制：程序运行在受管目录里，被当作低权限进程。\n"
                  + "把 GeZi-download.exe 复制到普通目录（例如 D:\\GeZi）再运行就能正常定位。"
                : "系统拒绝了资源管理器调用，请手动打开文件所在目录。";

            AppDialog.Show(this,
                "无法在资源管理器中定位该文件。\n\n"
                + tip
                + "\n\n文件完整路径（" + (copied ? "已复制到剪贴板" : "请手动复制") + "）：\n" + dest,
                "无法定位文件",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }

        /// <summary>尽力把文本放进剪贴板。剪贴板可能被别的进程独占（COM 异常）， 所以失败是正常分支，调用方据此调整提示文案。</summary>
        private static bool TryCopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>按路径打开文件（供历史窗口复用「打开」逻辑）。</summary>
        private void OpenTaskFileByPath(string path)
        {
            if (!ShellLaunch.OpenFile(path))
                Log("打开失败，请手动到下载目录查看：" + path);
        }

        /// <summary>启动时读取未完成任务记录，让用户决定**逐条/批量续传**，而不是只提示一句。</summary>
        // ---- 检查更新（2026-10-11） ----

        /// <summary>启动检查确认有新版本后的回调（UI 线程）。</summary>
        private void OnUpdateFound(GitHubRelease m)
        {
            try
            {
                if (m == null) return;
                NotifyUpdateToast(m.Version, m.AssetSize);
            }
            catch
            {
                // 更新提示仅附加；失败不影响检查。
            }
        }

        /// <summary>本次进程里已经提示过的版本（同一版本不重复弹气泡）。</summary>
        private string _updateNotifiedVersion;

        /// <summary>启动时先用**落盘的结论**提示一次。</summary>
        private void NotifyCachedUpdateIfAny()
        {
            try
            {
                if (_settings == null) return;
                UpdateVersion latest;
                if (!UpdateVersion.TryParse(_settings.UpdateLatestVersion, out latest) || latest == null) return;
                if (UpdateService.CurrentVersion != null && latest.CompareTo(UpdateService.CurrentVersion) <= 0) return;
                // 2026-12-27：不依赖 HasUpdate 状态——直接按落盘版本比较（忽略只针对该版本，新版本仍提示）。
                if (UpdateService.IsIgnored(latest)) return;
                NotifyUpdateToast(latest, 0);
            }
            catch
            {
                // 缓存仅启动提示；读不到走网络。
            }
        }

        /// <summary>右下角气泡提示有新版本（同一版本一次进程只弹一次）。</summary>
        private void NotifyUpdateToast(UpdateVersion version, long assetSize)
        {
            if (version == null) return;
            string key = version.ToString();
            if (!string.IsNullOrEmpty(key) && key == _updateNotifiedVersion) return;
            _updateNotifiedVersion = key;

            // 🚨2026-11-04：统一Util.FormatSize，仅一份字节格式化。
            string size = assetSize > 0 ? "，" + Util.FormatSize(assetSize) : "";
            NotifyToast.Show("发现新版本 v" + key,
                "打开「关于 → 检查更新」查看更新说明并下载" + size, null);
            Log("发现新版本 v" + key + " — 可在「关于」页点击「检查更新」。");
        }

        /// <summary>删除文件或目录，失败静默（供丢弃续传用）。</summary>
        private static void TryDeletePath(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 调用方已Exists复核；再抛打断整批。
            }
        }

        /// <summary>把当前视觉树抓成位图。 ⚠️ 用 RenderTargetBitmap（同步绘制视觉树），不用屏幕截图 —— 不会把别的程序拍进来，也不受窗口遮挡/最小化影响。</summary>
        private static RenderTargetBitmap CaptureRoot(FrameworkElement rootEl, double scale = 1.0)
        {
            // ⚠️2026-10-18拒绝过渡模糊。
            var dpi = VisualTreeHelper.GetDpi(rootEl);
            double sx = dpi.DpiScaleX * scale;
            double sy = dpi.DpiScaleY * scale;
            int w = Math.Max(1, (int)Math.Ceiling(rootEl.ActualWidth * sx));
            int h = Math.Max(1, (int)Math.Ceiling(rootEl.ActualHeight * sy));
            var bmp = new RenderTargetBitmap(w, h, 96 * sx, 96 * sy, PixelFormats.Pbgra32);
            bmp.Render(rootEl);
            return bmp;
        }

        private void OnBrowseOutDir(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = _settings.OutDir })
            {
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _settingsPage.OutDirBox.Text = dlg.SelectedPath;
                    ApplySettings();   // 即时生效（没有"保存"按钮了）
                }
            }
        }

        /// <summary>这个任务实际会走「顺序写」还是「共写」。</summary>
        private bool IsSequentialStorageFor(TaskItem item)
        {
            // 🚨2026-11-22恒共写。
            return false;
        }

        /// <summary>在文件资源管理器中打开当前下载目录；目录不存在时先创建。</summary>
        internal void OnOpenOutDir(object sender, RoutedEventArgs e)
        {
            try
            {
                // 用真正生效的下载目录，不依赖设置页是否已创建或输入框里的未保存草稿。
                string dir = EffectiveOutDir();
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    LogDetail("下载目录不存在，已创建: " + dir);
                }
                // 先shell，再explorer；皆败弹窗。
                if (!ShellLaunch.OpenFolder(dir))
                {
                    Log("打不开下载目录，请手动打开：" + dir);
                    AppDialog.Show(this,
                        "无法打开下载目录。\n\n请手动复制下方路径到资源管理器：\n\n" + dir,
                        "需要手动打开",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                LogDetail("打开下载目录失败: " + ex.Message);
            }
        }

        private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingNav)
                return;
            try
            {
                int i = NavList.SelectedIndex;
                if (i < 0 || i == Tabs.SelectedIndex)
                    return;
                _syncingNav = true;
                Tabs.SelectedIndex = i;
            }
            catch
            {
                // _syncingNav在finally复位；失败不卡联动。
            }
            finally { _syncingNav = false; }
            RefreshLogViewIfStale();
        }

        private void OnTabsSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingNav)
                return;
            try
            {
                int i = Tabs.SelectedIndex;
                if (i < 0 || i == NavList.SelectedIndex)
                    return;
                _syncingNav = true;
                NavList.SelectedIndex = i;
            }
            catch
            {
                // 同步失败仅侧栏选中未跟上；finally已复位_syncingNav。
            }
            finally { _syncingNav = false; }
            RefreshLogViewIfStale();
        }

        /// <summary>切页结束后补刷日志视图（如果它在没人看时挂起了）。</summary>
        private void RefreshLogViewIfStale()
        {
            try
            {
                if (_logViewDirty)
                    FlushLogs();
            }
            catch
            {
                // 日志补刷仅显示层；失败留_logViewDirty，FlushLogs再刷。
            }
        }
    }
}

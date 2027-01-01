// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;
using GeZi.Core.Api;
using GeZi.Core.Support;
using GeZi.Providers.Shared;

namespace GeZi.Providers.Quark
{
    /// <summary>把已验证的 适配成统一的 。</summary>
    public sealed class QuarkProviderAdapter : IPanProvider, IPanLoginStateSource
    {
        private readonly QuarkClient _client;
        private readonly bool _ownsClient;

        public QuarkProviderAdapter(QuarkClient client, bool ownsClient = false)
        {
            if (client == null)
                throw new ArgumentNullException("client");
            _client = client;
            _ownsClient = ownsClient;
        }

        public QuarkProviderAdapter(string cookie)
            : this(new QuarkClient(cookie), ownsClient: true)
        {
        }

        /// <summary>底层夸克客户端（UI 需要夸克特有功能时可直接用）。</summary>
        public QuarkClient Inner
        {
            get { return _client; }
        }

        public PanKind Kind
        {
            get { return PanKind.Quark; }
        }

        public string DisplayName
        {
            get { return "夸克网盘"; }
        }

        public PanCapabilities Capabilities
        {
            get
            {
                return new PanCapabilities
                {
                    TransferFree = true,
                    NeedsCaptcha = false,
                    NeedsSignature = false,
                    SupportsPasscode = true,
                    SupportsSubFolder = true,
                    RequiresLogin = true,
                    Note = "本项目的主力网盘，取链链路已长期验证。",
                };
            }
        }

        public bool IsLoggedIn
        {
            get { return !string.IsNullOrEmpty(_client.CookieStr); }
        }

        /// <summary>账号展示名。夸克客户端把昵称放在 ValidateAsync 的返回值里、 不自己存字段，所以由调用方在校验成功后写回这里。</summary>
        public string AccountName { get; set; } = "";

        /// <summary>夸克/UC 的账号身份取自 Cookie（__pus），由 AccountIdentity 解析，这里不给。</summary>
        public string AccountId
        {
            get { return ""; }
        }

        /// <summary>头像直接读底层夸克客户端的探测结果（avatarUri），没有就是空串。</summary>
        public string AvatarUrl
        {
            get { return _client.AvatarUrl ?? ""; }
        }

        /// <summary>最近一次校验的统一结论（见 ）。</summary>
        public PanLoginState LoginState
        {
            get { return _client.LoginState; }
        }

        public async Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default)
        {
            if (shareRef == null)
                throw new QuarkApiException("分享引用为空。");

            string stoken = await _client.GetStokenAsync(shareRef.ShareId, shareRef.Passcode ?? "", cancel)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(stoken))
                throw new QuarkApiException("分享链接无效或提取码错误（未取到分享凭证）。");

            string pdir = string.IsNullOrEmpty(parentFid) ? "0" : parentFid;
            var entries = await _client.ShareDetailAsync(shareRef.ShareId, stoken, pdir, cancel)
                .ConfigureAwait(false);

            var result = new List<PanFileEntry>();
            if (entries != null)
            {
                foreach (var e in entries)
                {
                    result.Add(new PanFileEntry
                    {
                        Fid = e.Fid,
                        Name = e.Name,
                        Size = e.Size,
                        IsDir = e.IsDir,
                        Token = e.Token,
                        ModifiedAtUtc = e.ModifiedAtUtc,
                    });
                }
            }
            return result;
        }

        public async Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            if (shareRef == null)
                throw new QuarkApiException("分享引用为空。");
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();

            string stoken = await _client.GetStokenAsync(shareRef.ShareId, shareRef.Passcode ?? "", cancel)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(stoken))
                throw new QuarkApiException("分享链接无效或提取码错误（未取到分享凭证）。");

            var fids = new List<string>();
            var tokens = new List<string>();
            foreach (var f in files)
            {
                fids.Add(f.Fid);
                tokens.Add(f.Token ?? "");
            }

            var links = await _client.GetShareDownloadAsync(fids, tokens, shareRef.ShareId, stoken, cancel)
                .ConfigureAwait(false);

            var result = new List<DownloadLink>();
            if (links != null)
                result.AddRange(links);
            return result;
        }

        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();

            var fids = new List<string>();
            foreach (var f in files)
                fids.Add(f.Fid);

            var links = await _client.GetDownloadAsync(fids, false, cancel).ConfigureAwait(false);
            var result = new List<DownloadLink>();
            if (links != null)
                result.AddRange(links);
            return result;
        }

        // ---------------- 自有网盘浏览 ----------------

        /// <summary>最近一次校验失败的原因。</summary>
        public string LastError
        {
            get { return ""; }
        }

        /// <summary>校验登录态并取昵称（直接复用夸克客户端的实现）。</summary>
        public async Task<(bool ok, string nick)> ValidateAsync(CancellationToken cancel = default)
        {
            var (ok, nick) = await _client.ValidateAsync().ConfigureAwait(false);
            if (ok && !string.IsNullOrEmpty(nick))
                AccountName = nick;
            return (ok, nick);
        }

        /// <summary>列自己网盘目录（委托 ）。</summary>
        public async Task<IReadOnlyList<QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default)
        {
            var entries = await _client.ListDirAsync(
                string.IsNullOrEmpty(parentId) ? "0" : parentId).ConfigureAwait(false);
            var result = new List<QuarkFileEntry>();
            if (entries != null)
                result.AddRange(entries);
            return result;
        }

        /// <summary>查容量用量。</summary>
        public async Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default)
        {
            try
            {
                var (total, used) = await _client.GetCapacityAsync().ConfigureAwait(false);
                return new PanSpaceInfo { Total = total, Used = used };
            }
            catch
            {
                return new PanSpaceInfo();
            }
        }

        /// <summary>清理为取链而转存的中转副本。</summary>
        public async Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default(CancellationToken))
        {
            if (storedIds == null || storedIds.Count == 0)
                return;
            await _client.DeleteAsync(storedIds).ConfigureAwait(false);
            try { await _client.PurgeRecycleAsync(storedIds).ConfigureAwait(false); }
            catch
            {
                // 第一步（进回收站）已经成功；清空回收站失败只让文件暂留回收站，不能影响任务收尾。
            }
        }

        /// <summary>轻量探测分享是否还有效：**只换 stoken**，不列目录。</summary>
        public async Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default)
        {
            if (shareRef == null || string.IsNullOrEmpty(shareRef.ShareId))
                return new ShareProbeResult { Status = ShareProbeStatus.Unknown, Reason = "分享 ID 为空" };

            try
            {
                string stoken = await _client.GetStokenAsync(shareRef.ShareId, shareRef.Passcode ?? "")
                    .ConfigureAwait(false);
                if (string.IsNullOrEmpty(stoken))
                {
                    // 2026-12-04：换不到凭证**不能**直接判「链接已失效」——
                    // 限流/风控/服务端抖动都可能返回空。错标失效会让用户白重找一遍链接。
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "夸克云盘暂时判断不了（换不到分享凭证），过会儿再试",
                    };
                }
                return new ShareProbeResult { Status = ShareProbeStatus.Alive };
            }
            catch (QuarkApiException ex)
            {
                // 2026-12-04：原来这里**任何** QuarkApiException 都判「已失效」——
                return GeZi.Core.Support.ShareProbeClassifier.FromApiException(ex, "夸克云盘");
            }
            catch (Exception)
            {
                // 网络故障、TLS 失败等 —— **不能**当失效。
                return new ShareProbeResult
                {
                    Status = ShareProbeStatus.Unknown,
                    Reason = "网络没通，暂时判断不了",
                };
            }
        }

        /// <summary>把夸克接口的报错翻成一句人话。</summary>
        private static string DescribeProbeError(QuarkApiException ex)
        {
            string msg = ex != null && ex.Message != null ? ex.Message : "";
            if (msg.IndexOf("passcode", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("提取码", StringComparison.Ordinal) >= 0
                || msg.IndexOf("密码", StringComparison.Ordinal) >= 0)
                return "提取码不对";
            if (msg.IndexOf("失效", StringComparison.Ordinal) >= 0
                || msg.IndexOf("不存在", StringComparison.Ordinal) >= 0
                || msg.IndexOf("invalid", StringComparison.OrdinalIgnoreCase) >= 0)
                return "链接已失效";
            return "链接已失效或提取码不对";
        }

        /// <summary>删除用户网盘里的文件（委托给内部的 QuarkClient）。</summary>
        public async Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default(CancellationToken))
        {
            if (fileIds == null || fileIds.Count == 0)
                return;
            if (_client == null)
                throw new QuarkApiException("夸克客户端未就绪，无法删除。");
            await _client.DeleteAsync(fileIds).ConfigureAwait(false);
            try { await _client.PurgeRecycleAsync(fileIds).ConfigureAwait(false); } catch { /* 删除的第一步（进回收站）已成功；彻底清空回收站是第二步，失败只意味着文件暂留回收站占配额。 */ }
        }

        public void Dispose()
        {
            if (_ownsClient && _client != null)
            {
                try { _client.Dispose(); } catch { /* Client 释放失败没有补救动作，Dispose 不应抛。 */ }
            }
        }
    }
}
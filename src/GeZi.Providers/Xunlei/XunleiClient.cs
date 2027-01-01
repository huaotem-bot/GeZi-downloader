// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Core.Api;
using GeZi.Providers.Shared;

namespace GeZi.Providers.Xunlei
{
    /// <summary>迅雷云盘客户端（免转存取直链）。</summary>
    public sealed partial class XunleiClient : IPanProvider, IPanLoginStateSource, IPanShareSaver
    {
        private readonly HttpClient _http;
        private readonly HttpClientHandler _handler;
        private readonly string _apiBase;
        /// <summary>captcha 盾主机（默认官方地址；自检时指向 mock 服务器）。</summary>
        private readonly string _authBase;

        /// <summary>网页路线取验证码的钩子（由 UI 层注入）。</summary>
        public Func<string, Task<(string captcha, string deviceId, string altDeviceId)>> CaptchaRefresher;

        private string _panToken;
        private string _captchaToken;

        /// <summary>账号登录的 refresh_token（用于请求层 401 自动续期；没有则为空）。</summary>
        private readonly string _refreshToken;

        /// <summary>网页登录的 refresh_token（同上；与账号登录是两套 OAuth 客户端）。</summary>
        private readonly string _webRefreshToken;

        /// <summary>请求层自动续期只做一次：新 token 仍 401 就直接失败，避免风暴。</summary>
        private bool _tokenRenewTried;

        /// <summary>请求层自动续期成功后的回调：(新 access_token, 新 refresh_token, 是否来自网页登录)。</summary>
        public Action<string, string, bool> TokenRenewed { get; set; }

        /// <summary>申请 captcha 的互斥闸门。</summary>
        private readonly System.Threading.SemaphoreSlim _captchaGate =
            new System.Threading.SemaphoreSlim(1, 1);

        /// <summary>最近一次申请 captcha 失败的原因（空 = 成功或还没试过）。</summary>
        private string _lastCaptchaError = "";

        /// <summary>诊断日志钩子，由主程序挂到落盘日志（Detail 级）。</summary>
        public static Action<string> Log;

        private string _accountName = "";
        /// <summary>账号头像 URL（/drive/v1/about 里的头像字段），取不到为空串。</summary>
        private string _avatarUrl = "";
        /// <summary>最近一次校验失败的原因，供界面显示（成功时为空串）。</summary>
        private string _lastError = "";
        private string _deviceId;
        /// <summary>2026-12-27：App 体系（安卓协议）设备号（32 位 hex）——App 路线 captcha_sign 必须用它，用网页设备号 wdi10.… 会 400 device not match。</summary>
        private string _appDeviceId;
        /// <summary>请求里用的 client_id，从 pan_token 的 JWT aud 解析。</summary>
        private string _clientId = "";
        /// <summary>从 access_token(JWT) 解析出的用户 ID，captcha/init 的 meta 需要它。</summary>
        private string _userId = "";
        /// <summary>分享的 pass_code_token（按 share_id 缓存）。</summary>
        private readonly Dictionary<string, string> _sharePassCodeTokens =
            new Dictionary<string, string>();
        private bool _disposed;

        /// <param name="panToken">网页版登录态（Authorization: Bearer &lt;panToken&gt;）。</param>
        /// <param name="captchaToken">极验滑块验证通过后得到的 x-captcha-token，可为空。</param>
        /// <param name="apiBase">API 根地址（默认真实端点）。</param>
        /// <param name="authBase">captcha 盾主机（默认官方地址）。</param>
        public XunleiClient(string panToken = null, string captchaToken = null, string apiBase = null,
            string deviceId = null, string authBase = null,
            string refreshToken = null, string webRefreshToken = null,
            string appDeviceId = null)
        {
            _panToken = panToken ?? "";
            _captchaToken = captchaToken ?? "";
            _refreshToken = refreshToken ?? "";
            _webRefreshToken = webRefreshToken ?? "";
            _apiBase = string.IsNullOrEmpty(apiBase) ? XunleiConstants.ApiBase : apiBase.TrimEnd('/');
            _authBase = string.IsNullOrEmpty(authBase) ? XunleiConstants.AuthBase : authBase.TrimEnd('/');
            // 实测：缺 device_id 报 "device_id is empty"。
            _deviceId = deviceId ?? "";
            _appDeviceId = appDeviceId ?? "";

            _handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                MaxConnectionsPerServer = 32,
            };
            NetworkOptions.ApplyTo(_handler);
            _http = new HttpClient(_handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        public PanKind Kind
        {
            get { return PanKind.Xunlei; }
        }

        public string DisplayName
        {
            get { return "迅雷云盘"; }
        }

        public PanCapabilities Capabilities
        {
            get
            {
                return new PanCapabilities
                {
                    TransferFree = true,
                    // captcha_token 自动申请，手贴仅兜底
                    NeedsCaptcha = true,
                    NeedsSignature = false,
                    SupportsPasscode = true,
                    SupportsSubFolder = true,
                    RequiresLogin = true,
                    Note = "验证码 token 由客户端自动申请（captcha/init），无需用户操作；" +
                           "风控变动较频繁，失败时可在设置里手动粘贴兜底。",
                };
            }
        }

        public bool IsLoggedIn
        {
            get { return !string.IsNullOrEmpty(_panToken); }
        }

        public string AccountName
        {
            get { return _accountName ?? ""; }
        }

        /// <summary>迅雷的账号 id（OAuth 的 sub）在**凭证串**里，不在客户端实例上 —— 由 AccountIdentity.AccountIdFrom 从 xlrec:at|rt|sub|dev|cap 解析。</summary>
        public string AccountId
        {
            get { return ""; }
        }

        /// <summary>账号头像 URL。迅雷把头像放在 /drive/v1/about 的头像字段里 （实测可能是 icon / avatar / portrait 之一，各家版本不一致）， 取不到就是空串 → 界面回退昵称首字。</summary>
        public string AvatarUrl
        {
            get { return _avatarUrl ?? ""; }
        }

        /// <summary>设置/更新验证码 token。</summary>
        public void SetCaptchaToken(string token)
        {
            _captchaToken = token ?? "";
        }

        public bool HasCaptchaToken
        {
            get { return !string.IsNullOrEmpty(_captchaToken); }
        }

        /// <summary>当前 pan_token（持久化用；调用方负责加密）。</summary>
        public string PanToken
        {
            get { return _panToken ?? ""; }
        }

        // ---- 分享列目录 ----

        /// <summary>列出分享目录。 迅雷的分享是两个接口，不是一个： 根目录 GET /drive/v1/share：带 share_id + pass_code， 返回文件列表、share_status 与 pass_code_toke…</summary>
        public async Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default)
        {
            if (shareRef == null)
                throw new QuarkApiException("分享引用为空。");

            // 迅雷根 parent_id 为空串非 "0"（wenxi xunlei.dart:508 rootId: ''）。
            // 上层传夸克的 "0" 须归一为空串。
            string parent = (parentFid == null || parentFid == "0") ? "" : parentFid;
            bool isRoot = string.IsNullOrEmpty(parent);

            var merged = new List<PanFileEntry>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            string pageToken = "";

            for (int page = 0; page < 100; page++)
            {
                var query = new Dictionary<string, string>
                {
                    { "share_id", shareRef.ShareId },
                    { "limit", XunleiConstants.PageSize.ToString() },
                    { "page_token", pageToken ?? "" },
                    // 缺 device_id 报 "device_id is empty"
                    { XunleiConstants.DeviceIdParam, _deviceId },
                    { XunleiConstants.ClientIdParam, XunleiConstants.ClientId },
                };

                string url;
                if (isRoot)
                {
                    query["pass_code"] = shareRef.Passcode ?? "";
                    url = _apiBase + XunleiConstants.ShareRootPath;
                }
                else
                {
                    query["parent_id"] = parent;
                    // 子目录须 pass_code_token，否则判「提取码未验证」。
                    string pct;
                    if (!_sharePassCodeTokens.TryGetValue(shareRef.ShareId, out pct))
                        pct = "";
                    if (string.IsNullOrEmpty(pct))
                    {
                        // 无缓存（直跳子目录）→先打根目录取 token。
                        await PrimeSharePassCodeTokenAsync(shareRef, cancel).ConfigureAwait(false);
                        _sharePassCodeTokens.TryGetValue(shareRef.ShareId, out pct);
                    }
                    query["pass_code_token"] = pct ?? "";
                    url = _apiBase + XunleiConstants.ShareDetailPath;
                }

                var res = await GetJsonAsync(url, query, cancel).ConfigureAwait(false);

                // 提取码状态：三种情况 HTTP 200 + files 空数组，
                // 不识别则误判「目录为空」（refs/YunX XunleiApi.getShare）。
                if (isRoot)
                {
                    string status = PanJson.AsString(PanJson.Get(res, "share_status")) ?? "";
                    if (status == "PASS_CODE_EMPTY")
                        throw new QuarkApiException("该迅雷分享需要提取码，请在链接后面带上提取码（或填在提取码框）。");
                    if (status == "PASS_CODE_NEED")
                        throw new QuarkApiException("该迅雷分享需要提取码。");
                    if (status == "PASS_CODE_ERROR")
                        throw new QuarkApiException("迅雷分享提取码错误。");

                    string pct = PanJson.AsString(PanJson.Get(res, "pass_code_token")) ?? "";
                    if (!string.IsNullOrEmpty(pct))
                        _sharePassCodeTokens[shareRef.ShareId] = pct;
                }

                var files = PanJson.AsArray(PanJson.Get(res, "files"))
                            ?? PanJson.AsArray(PanJson.Get(res, "list"));
                if (files == null)
                {
                    // 密码错/链接失效→接口返错误信息
                    string msg = PanJson.AsString(PanJson.Get(res, "error_description"))
                                 ?? PanJson.AsString(PanJson.Get(res, "message"))
                                 ?? PanJson.AsString(PanJson.Get(res, "error")) ?? "未返回文件列表";
                    throw new QuarkApiException("迅雷云盘读取分享失败：" + msg
                        + "（分享可能失效，或提取码错误）。");
                }

                int added = 0;
                foreach (var it in files)
                {
                    var e = NormalizeEntry(it);
                    if (!string.IsNullOrEmpty(e.Fid) && !seenIds.Add(e.Fid))
                        continue;
                    merged.Add(e);
                    added++;
                }

                pageToken = PanJson.AsString(PanJson.Get(res, "next_page_token")) ?? "";
                if (added == 0 || string.IsNullOrEmpty(pageToken))
                    break;
            }

            return merged;
        }

        /// <summary>轻量探测分享是否还有效：**只打一次分享根目录（limit=1）**，不翻页、不取文件列表。</summary>
        public async Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default)
        {
            if (shareRef == null || string.IsNullOrEmpty(shareRef.ShareId))
                return new ShareProbeResult { Status = ShareProbeStatus.Unknown, Reason = "分享 ID 为空" };

            try
            {
                var query = new Dictionary<string, string>
                {
                    { "share_id", shareRef.ShareId },
                    { "pass_code", shareRef.Passcode ?? "" },
                    { "limit", "1" },
                    { "page_token", "" },
                    { XunleiConstants.DeviceIdParam, _deviceId },
                    { XunleiConstants.ClientIdParam, XunleiConstants.ClientId },
                };

                object res = await GetJsonAsync(_apiBase + XunleiConstants.ShareRootPath, query, cancel)
                    .ConfigureAwait(false);

                string status = PanJson.AsString(PanJson.Get(res, "share_status")) ?? "";
                if (status == "PASS_CODE_ERROR")
                {
                    // 提取码不对只说明这次没给对码，不等于分享被删。
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "提取码不对，暂时判断不了",
                    };
                }
                if (status == "PASS_CODE_EMPTY" || status == "PASS_CODE_NEED")
                {
                    // 需提取码，暂不能判失效。
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "需要提取码才能判断",
                    };
                }

                // 有错误描述且无文件列表⇒真失效或限流/风控。
                // 2026-12-04：原「有 error_description 即失效」，限流误判；今交统一措辞判据。
                string err = PanJson.AsString(PanJson.Get(res, "error_description"))
                             ?? PanJson.AsString(PanJson.Get(res, "message"))
                             ?? PanJson.AsString(PanJson.Get(res, "error")) ?? "";
                if (!string.IsNullOrEmpty(err)
                    && PanJson.AsArray(PanJson.Get(res, "files")) == null
                    && PanJson.AsArray(PanJson.Get(res, "list")) == null)
                {
                    if (GeZi.Core.Support.ShareProbeClassifier.LooksInvalidByWording(err))
                    {
                        return new ShareProbeResult
                        {
                            Status = ShareProbeStatus.Invalid,
                            Reason = "链接已失效",
                        };
                    }
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "迅雷云盘暂时判断不了，过会儿再试",
                    };
                }

                return new ShareProbeResult { Status = ShareProbeStatus.Alive };
            }
            catch (QuarkApiException ex)
            {
                // 2026-12-04：原手写判据：msg.Contains("失效") 误判「登录态已失效」，
                // 429/5xx/超时无分支→四家统一 ShareProbeClassifier。
                return GeZi.Core.Support.ShareProbeClassifier.FromApiException(ex, "迅雷云盘");
            }
            catch (Exception)
            {
                return new ShareProbeResult
                {
                    Status = ShareProbeStatus.Unknown,
                    Reason = "网络没通，暂时判断不了",
                };
            }
        }

        /// <summary>只打一次分享根目录，把 pass_code_token 取回来缓存。</summary>
        private async Task PrimeSharePassCodeTokenAsync(PanShareRef shareRef,
            CancellationToken cancel)
        {
            try
            {
                var query = new Dictionary<string, string>
                {
                    { "share_id", shareRef.ShareId },
                    { "pass_code", shareRef.Passcode ?? "" },
                    { "limit", "1" },
                    { "page_token", "" },
                    { XunleiConstants.DeviceIdParam, _deviceId },
                    { XunleiConstants.ClientIdParam, XunleiConstants.ClientId },
                };
                var res = await GetJsonAsync(_apiBase + XunleiConstants.ShareRootPath,
                    query, cancel).ConfigureAwait(false);
                string pct = PanJson.AsString(PanJson.Get(res, "pass_code_token")) ?? "";
                if (!string.IsNullOrEmpty(pct))
                    _sharePassCodeTokens[shareRef.ShareId] = pct;
            }
            catch
            {
                // 取不到就交子目录请求报错，勿掩盖
            }
        }

        // ---- 免转存取直链 ----

        /// <summary>取分享文件的直链。 🚨 迅雷没有真正的「免转存」：GET /drive/v1/files/{id} 只认自己 网盘里的 file_id，拿分享里的 file_id 直接问会 not_found。</summary>
        /// <summary>默认转存路线：迅雷分享先转存到 GeZi 临时文件夹再取链。</summary>
        public Task<IReadOnlyList<DownloadLink>> SaveShareAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            return GetShareDownloadLinksAsync(shareRef, files, cancel);
        }

        public async Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();

            // 此处不拦无 captcha_token：PostJsonAsync/GetJsonAsync 遇
            // captcha_required 自动申请，失败才抛并带原始错误。

            // pass_code_token 为进子目录/转存门票，列根目录已取；
            // 仅「带子目录 ID 直入」会缺，此处补取。
            string pct;
            if (!_sharePassCodeTokens.TryGetValue(shareRef.ShareId, out pct)
                || string.IsNullOrEmpty(pct))
            {
                await PrimeSharePassCodeTokenAsync(shareRef, cancel).ConfigureAwait(false);
                _sharePassCodeTokens.TryGetValue(shareRef.ShareId, out pct);
            }

            var result = new List<DownloadLink>();

            // 2026-12-04：迅雷分享部分文件自带直链（web_content_link/link.url），
            var pending = new List<PanFileEntry>(files.Count);
            foreach (var f in files)
            {
                if (!string.IsNullOrEmpty(f.DirectUrl)
                    && GeZi.Core.Support.LinkQuality.HasAdequateLifetime(f.DirectUrl))
                {
                    result.Add(new DownloadLink
                    {
                        Fid = f.Fid,
                        DownloadUrl = f.DirectUrl,
                        Name = f.Name,
                        Size = f.Size,
                        Md5 = f.Md5,
                        Sha1 = f.Sha1,
                        Sha256 = f.Sha256,
                    });
                }
                else
                {
                    pending.Add(f);
                }
            }
            if (pending.Count == 0)
            {
                // 全命中分享直链：零转存直接返回。
                return result;
            }

            var trash = new List<string>();     // 本次转存出来的文件 id（清理时逐个对账）
            string tempFolderId = null;
            string lastErr = null;
            // 已交 DownloadLink.StoredId 的 id 才留给下载。
            var handedOffIds = new HashSet<string>(StringComparer.Ordinal);

            try
            {
                tempFolderId = await EnsureTempFolderAsync(cancel).ConfigureAwait(false);

                // 2026-12-20：转存前先看中转文件夹里有没有**同名同大小**的副本。
                var existingByName = new Dictionary<string, string>(StringComparer.Ordinal);
                // 只有名字的索引：续传记录往往没有 Size（旧记录甚至连 SavedFid 都没有），
                // 这时按同名复用就行 —— 同一个中转文件夹里的同名文件就是同一份副本。
                var existingByNameOnly = new Dictionary<string, string>(StringComparer.Ordinal);
                try
                {
                    var listing = await ListOwnDirAsync(tempFolderId, cancel).ConfigureAwait(false);
                    if (listing != null)
                    {
                        foreach (var e in listing)
                        {
                            if (e == null || string.IsNullOrEmpty(e.Fid) || string.IsNullOrEmpty(e.Name))
                                continue;
                            string key = e.Name + "|" + e.Size;
                            if (!existingByName.ContainsKey(key))
                                existingByName[key] = e.Fid;
                            if (!existingByNameOnly.ContainsKey(e.Name))
                                existingByNameOnly[e.Name] = e.Fid;
                        }
                    }
                }
                catch
                {
                    // 列不出就当没有：退回「无条件转存」，最坏多一份残留，不影响下载。
                }

                foreach (var f in pending)
                {
                    try
                    {
                        bool reused = false;
                        string storedId = null;
                        string lookup = (f.Name ?? "") + "|" + (f.Size > 0 ? f.Size : 0);
                        if (!string.IsNullOrEmpty(f.Name) && existingByName.TryGetValue(lookup, out storedId))
                        {
                            // 复用已有副本：**不**登记到 StoredId（它可能正被别的任务使用，
                            // 由本任务删掉会让那边在途分片全部回源失败），只用于本次取链。
                            reused = true;
                            existingByName.Remove(lookup);
                            existingByNameOnly.Remove(f.Name);
                            Diag("[迅雷] 复用中转副本，不再重复转存：" + f.Name);
                        }
                        else if (!string.IsNullOrEmpty(f.Name) && f.Size <= 0
                                 && existingByNameOnly.TryGetValue(f.Name, out storedId))
                        {
                            // 续传记录没带大小：同名即同一份。
                            reused = true;
                            existingByNameOnly.Remove(f.Name);
                            Diag("[迅雷] 复用同名中转副本（续传记录无大小），不再重复转存：" + f.Name);
                        }
                        if (string.IsNullOrEmpty(storedId))
                        {
                            storedId = await RestoreShareFileAsync(shareRef, pct, f, tempFolderId,
                                cancel).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(storedId))
                                trash.Add(storedId);
                        }
                        if (string.IsNullOrEmpty(storedId))
                        {
                            lastErr = string.Format("「{0}」转存后未返回文件 ID", f.Name);
                            continue;
                        }

                        var res = await FetchFileDetailAsync(storedId, cancel).ConfigureAwait(false);

                        string url = ExtractDownloadUrl(res);
                        if (string.IsNullOrEmpty(url))
                        {
                            lastErr = string.Format("「{0}」未返回直链", f.Name);
                            continue;
                        }

                        result.Add(new DownloadLink
                        {
                            Fid = f.Fid,
                            DownloadUrl = url,
                            Name = f.Name,
                            Size = f.Size > 0 ? f.Size : PanJson.AsLong(PanJson.Get(res, "size")),
                            Md5 = NormalizeMd5OrNull(f.Md5) ?? NormalizeMd5OrNull(PanJson.AsString(PanJson.Get(res, "hash"))),
                            Sha1 = f.Sha1,
                            Sha256 = f.Sha256,
                            // 复用的副本不归本任务清理（可能还有别的任务在用）；ReusedStoredId 供上层写回 SavedFid。
                            StoredId = reused ? null : storedId,
                            StoredFileId = storedId,
                            ReusedStoredId = reused ? storedId : null,
                        });
                        if (!reused)
                            handedOffIds.Add(storedId);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastErr = string.Format("「{0}」取直链失败：{1}", f.Name, ex.Message);
                    }
                }
            }
            finally
            {
                // 2026-12-04 修泄漏：旧用 bool handedOff（本轮任一链成功）→ 第 2 个文件失败时其转存副本永不删。
                var orphans = new List<string>();
                foreach (string id in trash)
                {
                    if (!handedOffIds.Contains(id))
                        orphans.Add(id);
                }
                if (orphans.Count > 0)
                {
                    try
                    {
                        await BatchDeleteAsync(orphans, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { /* 这些是没人接手的转存副本，删不掉就永久留在用户网盘里；清理失败不该盖住取链结果，但必须留痕。 */ }
                }
            }

            if (result.Count == 0 && !string.IsNullOrEmpty(lastErr))
                throw new QuarkApiException(lastErr);

            return result;
        }

        /// <summary>拿到（必要时创建）转存用的临时文件夹，返回其 id。</summary>
        private async Task<string> EnsureTempFolderAsync(CancellationToken cancel)
        {
            string existing = await FindRootFolderAsync(XunleiConstants.TempFolderName, cancel)
                .ConfigureAwait(false);
            if (!string.IsNullOrEmpty(existing))
                return existing;

            var body = new Dictionary<string, object>
            {
                { "name", XunleiConstants.TempFolderName },
                { "parent_id", "" },
                { "kind", "drive#folder" },
            };

            var res = await PostJsonAsync(XunleiConstants.FilesPath, body, cancel).ConfigureAwait(false);

            // 响应或 {"file":{...}} 或直接文件对象。
            object node = PanJson.Get(res as Dictionary<string, object>, "file") ?? res;
            string id = PanJson.AsString(PanJson.Get(node, "id"));
            if (string.IsNullOrEmpty(id))
                throw new QuarkApiException("迅雷云盘：创建临时转存目录失败（未返回 id）");
            return id;
        }

        /// <summary>在自己网盘根目录按名字找文件夹，找不到返回 null。</summary>
        private async Task<string> FindRootFolderAsync(string name, CancellationToken cancel)
        {
            try
            {
                var query = new Dictionary<string, string>
                {
                    { "parent_id", "" },
                    { "limit", "100" },
                    { "page_token", "" },
                    { XunleiConstants.DeviceIdParam, _deviceId },
                    { XunleiConstants.ClientIdParam, XunleiConstants.ClientId },
                };
                var res = await GetJsonAsync(_apiBase + XunleiConstants.FilesPath, query, cancel)
                    .ConfigureAwait(false);

                foreach (var one in PanJson.AsArray(PanJson.Get(res as Dictionary<string, object>, "files"))
                         ?? new object[0])
                {
                    string n = PanJson.AsString(PanJson.Get(one, "name"));
                    string kind = PanJson.AsString(PanJson.Get(one, "kind")) ?? "";
                    if (string.Equals(n, name, StringComparison.Ordinal)
                        && kind.IndexOf("folder", StringComparison.OrdinalIgnoreCase) >= 0)
                        return PanJson.AsString(PanJson.Get(one, "id"));
                }
            }
            catch
            {
                // 列不出当无，后面新建（重名报错可接受）。
            }
            return null;
        }

        /// <summary>把一个分享文件转存到指定文件夹，返回它在自己网盘里的新 file_id。</summary>
        private async Task<string> RestoreShareFileAsync(PanShareRef shareRef, string passCodeToken,
            PanFileEntry file, string parentId, CancellationToken cancel)
        {
            var body = new Dictionary<string, object>
            {
                { "share_id", shareRef.ShareId },
                { "pass_code", shareRef.Passcode ?? "" },
                { "pass_code_token", passCodeToken ?? "" },
                { "parent_id", parentId ?? "" },
                { "ancestor_ids", new object[0] },
                { "file_ids", new object[] { file.Fid } },
                { "specify_parent_id", true },
            };

            var res = await PostJsonAsync(XunleiConstants.ShareRestorePath, body, cancel)
                .ConfigureAwait(false);

            var root = res as Dictionary<string, object>;

            // ① trace_file_ids：{"旧fid":"新fid"} JSON 串
            string trace = PanJson.AsString(PanJson.GetPath(root, "params", "trace_file_ids"));
            if (!string.IsNullOrEmpty(trace))
            {
                try
                {
                    var map = PanJson.AsDict(PanJson.Deserialize(trace));
                    string mapped = PanJson.AsString(PanJson.Get(map, file.Fid));
                    if (!string.IsNullOrEmpty(mapped))
                        return mapped;
                }
                catch { /* trace_file_ids 只是第一种线索：解析失败当作没有，后面还有数组形态与单值兜底。 */ }
            }

            // ② 再试数组形态（版本/接口不一）
            foreach (var key in new[] { "recycle_files", "restore_files", "files" })
            {
                var arr = PanJson.AsArray(PanJson.Get(root, key));
                if (arr != null && arr.Length > 0)
                {
                    string id = PanJson.AsString(PanJson.Get(arr[0], "id"));
                    if (!string.IsNullOrEmpty(id))
                        return id;
                }
            }

            // ③ 最后试单值
            return PanJson.AsString(PanJson.Get(root, "file_id"));
        }

        /// <summary>批量删除自己网盘里的文件（转存后清理用）。</summary>
        /// <remarks>
        /// 2026-12-26（issue #63）：迅雷的 files:batchDelete 只对**已在回收站**的文件生效，
        /// 直接调它不会释放空间（转存副本一直占着云盘，把账号顶出登录态）。
        /// 参照 LinkSwift 的清理流程：先逐个 PATCH /files/{id}/trash 移进回收站，再 batchDelete 永久删除。
        /// </remarks>
        private async Task BatchDeleteAsync(IList<string> ids, CancellationToken cancel)
        {
            if (ids == null || ids.Count == 0)
                return;

            var trashMethod = new HttpMethod("PATCH");
            foreach (string id in ids)
            {
                if (string.IsNullOrEmpty(id)) continue;
                try
                {
                    await SendWithCaptchaAsync(
                        _apiBase + "/drive/v1/files/" + Uri.EscapeDataString(id) + "/trash",
                        null, trashMethod, null, cancel).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // 已在回收站/已删除的文件 trash 会报错：继续走 batchDelete，由它给最终结论。
                }
            }

            var idArray = new object[ids.Count];
            for (int i = 0; i < ids.Count; i++)
                idArray[i] = ids[i];

            var body = new Dictionary<string, object>
            {
                { "ids", idArray },
                { "space", "" },
            };
            await PostJsonAsync(XunleiConstants.BatchDeletePath, body, cancel).ConfigureAwait(false);
        }

        /// <summary>清理「为取直链而转存」的文件（下载任务进入终态后由上层调用）。</summary>
        /// <summary>把文件从用户网盘删除（进回收站）。</summary>
        public async Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default)
        {
            if (fileIds == null || fileIds.Count == 0)
                return;
            PanLoginGuard.RequireLogin(PanKind.Xunlei, !string.IsNullOrEmpty(_panToken), "删除网盘文件");
            await BatchDeleteAsync(fileIds, cancel).ConfigureAwait(false);
        }

        public async Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default)
        {
            if (storedIds == null || storedIds.Count == 0)
                return;

            try
            {
                await BatchDeleteAsync(storedIds, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _lastError = "清理转存临时文件失败：" + ex.Message;
            }
        }

        /// <summary>清空「为取直链而转存」的临时文件夹（GeZi），返回删掉的文件数。</summary>
        public async Task<int> PurgeTempFolderAsync(CancellationToken cancel = default)
        {
            string tempId;
            try
            {
                tempId = await FindRootFolderAsync(XunleiConstants.TempFolderName, cancel)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _lastError = "查找迅雷中转文件夹失败：" + ex.Message;
                return 0;
            }
            if (string.IsNullOrEmpty(tempId))
                return 0;

            try
            {
                var listing = await ListOwnDirAsync(tempId, cancel).ConfigureAwait(false);
                if (listing == null || listing.Count == 0)
                    return 0;
                var ids = new List<string>();
                foreach (var e in listing)
                {
                    if (e != null && !string.IsNullOrEmpty(e.Fid) && !e.IsDir)
                        ids.Add(e.Fid);
                }
                if (ids.Count == 0)
                    return 0;
                await BatchDeleteAsync(ids, cancel).ConfigureAwait(false);
                return ids.Count;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _lastError = "清空迅雷中转文件夹失败：" + ex.Message;
                return 0;
            }
        }

        /// <summary>取自己网盘内文件的直链。</summary>
        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();

            PanLoginGuard.RequireLogin(PanKind.Xunlei, !string.IsNullOrEmpty(_panToken), "获取自有文件直链");

            // 2026-12-04：串行→4 路并发，各文件独立成败。
            // 迅雷仅 files/{id} 单文件接口，并发是唯一优化。
            string firstErr = null;
            var links = await LinkFetchFanout.RunAsync(files,
                async f =>
                {
                    var res = await FetchFileDetailAsync(f.Fid, cancel).ConfigureAwait(false);

                    string url = ExtractDownloadUrl(res);
                    if (string.IsNullOrEmpty(url))
                        return null;

                    return new DownloadLink
                    {
                        Fid = f.Fid,
                        DownloadUrl = url,
                        Name = f.Name,
                        Size = f.Size,
                        Md5 = f.Md5,
                        Sha1 = f.Sha1,
                        Sha256 = f.Sha256,
                    };
                },
                (f, ex) =>
                {
                    // 勿写 LastError（登录态校验原因），否则单个 404 误报「账号失效」；
                    // 走诊断通道。
                    if (firstErr == null)
                        firstErr = string.Format("「{0}」取直链失败：{1}", f.Name, ex.Message);
                },
                cancel).ConfigureAwait(false);

            // 部分失败须留痕：原串行版静默 continue，用户不知为何只下半。
            if (links.Count < files.Count && firstErr != null)
                Report("[取链] 迅雷 " + (files.Count - links.Count) + "/" + files.Count + " 个文件没拿到直链：" + firstErr);
            return links;
        }

        /// <summary>从文件详情里挖出直链。优先 links["application/octet-stream"].url（原始文件/VIP 链），再回退 web_content_link（普通用户限速链）、medias[].link.url、download_url。</summary>
        internal static string ExtractDownloadUrl(object res)
        {
            // 2026-12-23：先取原始文件链（同 wenxi xunlei.dart:697-701），
            // web_content_link 是普通用户限速地址，16 路并发下更容易 503。
            var links = PanJson.Get(res, "links");
            if (links != null)
            {
                string octet = PanJson.AsString(
                    PanJson.GetPath(links, "application/octet-stream", "url"));
                if (!string.IsNullOrEmpty(octet))
                    return octet;
            }

            string direct = PanJson.AsString(PanJson.Get(res, "web_content_link"));
            if (!string.IsNullOrEmpty(direct))
                return direct;

            var medias = PanJson.AsArray(PanJson.Get(res, "medias"));
            if (medias != null)
            {
                foreach (var m in medias)
                {
                    string u = PanJson.AsString(PanJson.GetPath(m, "link", "url"));
                    if (!string.IsNullOrEmpty(u))
                        return u;
                }
            }

            return PanJson.AsString(PanJson.Get(res, "download_url"));
        }

        // ---- 自有网盘浏览 ----

        /// <summary>校验登录态并取昵称。 用 /drive/v1/about：带合法 pan_token 时返回账号与空间信息， 失效时返回错误对象。</summary>
        /// <summary>最近一次校验失败的原因（成功时为空串）。</summary>
        public string LastError
        {
            get { return _lastError ?? ""; }
        }

        /// <summary>最近一次校验的统一结论（见 ）。</summary>
        public PanLoginState LoginState { get; private set; } = PanLoginState.Unknown("尚未校验登录态");

        public async Task<(bool ok, string nick)> ValidateAsync(CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(_panToken))
            {
                _lastError = "缺少 pan_token（网页里没读到，或粘贴为空）";
                LoginState = PanLoginState.Expired(_lastError);
                return (false, "");
            }
            LoginState = PanLoginState.Unknown("正在校验登录态");
            try
            {
                var res = await GetJsonAsync(_apiBase + "/drive/v1/about",
                    FileQuery(), cancel).ConfigureAwait(false);

                string name = PanJson.AsString(PanJson.Get(res, "name"))
                              ?? PanJson.AsString(PanJson.Get(res, "nick_name"))
                              ?? PanJson.AsString(PanJson.Get(res, "user_name")) ?? "";
                string err = PanJson.AsString(PanJson.Get(res, "error_description"))
                             ?? PanJson.AsString(PanJson.Get(res, "error"));
                if (!string.IsNullOrEmpty(err) && string.IsNullOrEmpty(name))
                {
                    _lastError = err;
                    return (false, "");
                }

                _accountName = name;
                // 头像：about 直给或嵌 user，两处皆试。
                var user = PanJson.Get(res, "user");
                string av = PanJson.AsString(PanJson.Get(res, "icon"))
                            ?? PanJson.AsString(PanJson.Get(res, "avatar"))
                            ?? PanJson.AsString(PanJson.Get(res, "avatar_url"))
                            ?? PanJson.AsString(PanJson.Get(res, "portrait"))
                            ?? PanJson.AsString(PanJson.Get(user, "icon"))
                            ?? PanJson.AsString(PanJson.Get(user, "avatar"))
                            ?? PanJson.AsString(PanJson.Get(user, "avatar_url"))
                            ?? PanJson.AsString(PanJson.Get(user, "portrait"));
                _avatarUrl = av ?? "";
                _lastError = "";
                string display = string.IsNullOrEmpty(name) ? "迅雷用户" : name;
                LoginState = PanLoginState.Ok(display);
                return (true, display);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // 调用方取消（切账号/关窗）非登录态问题，原样上抛。
                // 勿落入下面 catch：「已取消一个任务。」会记 LastError 并误导重登。
                throw;
            }
            catch (OperationCanceledException)
            {
                // 非我方取消→HttpClient 超时（.NET Framework 超时抛 TaskCanceledException）。
                // 属网络问题非令牌失效，须说明。
                _lastError = "校验超时（网络慢或连不上 pan.xunlei.com），请稍后重试";
                LoginState = PanLoginState.NetworkUnreachable(_lastError);
                return (false, "");
            }
            catch (Exception ex)
            {
                string msg = ex.Message ?? "";
                LoginState = PanLoginClassifier.FromXunleiException(ex);

                // 验证码失败≠令牌失效（2026-10-25 实测）：about 返回 captcha_invalid(9)，
                // 但 file/list 仍通；captcha 属附加风控，申请失败多因取不到真实 user_id（JWT），
                if (msg.IndexOf("captcha", StringComparison.OrdinalIgnoreCase) >= 0
                    || msg.IndexOf("验证码", StringComparison.Ordinal) >= 0)
                {
                    try
                    {
                        await ListOwnDirAsync("", cancel).ConfigureAwait(false);
                        _lastError = "";
                        if (string.IsNullOrEmpty(_accountName))
                            _accountName = "迅雷用户";
                        LoginState = PanLoginState.Ok(_accountName);
                        return (true, _accountName);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex2)
                    {
                        _lastError = "验证码申请失败，且列目录也不通：" + (ex2.Message ?? "");
                        // 风控/验证码分支不判失效（列目录失败或网络）。
                        LoginState = PanLoginState.Unknown(_lastError);
                        return (false, "");
                    }
                }

                _lastError = msg;
                return (false, "");
            }
        }

        /// <summary>列出自己网盘某个目录下的条目（ 空 = 根目录）。</summary>
        public async Task<IReadOnlyList<QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(_panToken))
                throw new QuarkApiException("迅雷云盘未登录：缺少 pan_token。");

            var result = new List<QuarkFileEntry>();
            long offset = 0;
            string pageToken = "";
            // 上限 200 页，防死循环。
            for (int page = 0; page < 200; page++)
            {
                var query = FileQuery();
                // 根传空串；"0" 也按根（同夸克/UC）
                query["parent_id"] = (string.IsNullOrEmpty(parentId) || parentId == "0")
                    ? "" : parentId;
                query["limit"] = XunleiConstants.PageSize.ToString();
                query["with_audit"] = "true";
                // 须带：否则返回回收站文件，删除仍在列、下载无直链（2026-11-14 修）。
                query["filters"] = XunleiConstants.NotTrashedFilter;

                // 翻页：有游标用游标（防漏/重），无则 offset 累加。
                if (!string.IsNullOrEmpty(pageToken))
                    query["page_token"] = pageToken;
                else
                    query["offset"] = offset.ToString();

                var res = await GetJsonAsync(_apiBase + "/drive/v1/files",
                    query, cancel).ConfigureAwait(false);

                var files = PanJson.AsArray(PanJson.Get(res, "files"))
                            ?? PanJson.AsArray(PanJson.Get(res, "list"));
                if (files == null)
                {
                    // 首页失败→真取不到（未登录/风控），报错非空列表
                    if (page == 0)
                    {
                        string msg = PanJson.AsString(PanJson.Get(res, "error_description"))
                                     ?? PanJson.AsString(PanJson.Get(res, "message"))
                                     ?? "未返回文件列表";
                        throw new QuarkApiException("迅雷云盘列目录失败：" + msg);
                    }
                    break;
                }

                foreach (var it in files)
                {
                    var e = NormalizeEntry(it);
                    result.Add(new QuarkFileEntry
                    {
                        Fid = e.Fid,
                        Name = e.Name,
                        Size = e.Size,
                        IsDir = e.IsDir,
                        Token = "",
                        ModifiedAtUtc = e.ModifiedAtUtc,
                    });
                }

                string next = PanJson.AsString(PanJson.Get(res, "next_page_token")) ?? "";
                if (!string.IsNullOrEmpty(next))
                {
                    pageToken = next;       // 有游标 → 下一轮按游标取
                    continue;
                }
                if (files.Length < XunleiConstants.PageSize)
                    break;                  // 没有游标且不足一页 → 末页
                pageToken = "";
                offset += files.Length;
            }
            return result;
        }

        /// <summary>查容量用量。 实测 /drive/v1/about 的真实返回（2026-10-24）： {"kind":"drive#about", "quota":{"kind":"drive#quota","limit":"10…</summary>
        public async Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default)
        {
            try
            {
                if (string.IsNullOrEmpty(_panToken))
                    return new PanSpaceInfo();

                var res = await GetJsonAsync(_apiBase + "/drive/v1/about",
                    FileQuery(), cancel).ConfigureAwait(false);

                long total = PanJson.AsLong(PanJson.GetPath(res, "quota", "limit"));
                long used = PanJson.AsLong(PanJson.GetPath(res, "quota", "usage"));

                // 兜底 1：老返回容量在顶层
                if (total <= 0)
                    total = PanJson.AsLong(PanJson.Get(res, "space"));
                if (used <= 0)
                    used = PanJson.AsLong(PanJson.Get(res, "space_used"));

                // 兜底 2：quotas 字典取首个有 limit 的
                if (total <= 0)
                {
                    var quotas = PanJson.Get(res, "quotas") as Dictionary<string, object>;
                    if (quotas != null)
                    {
                        foreach (var kv in quotas)
                        {
                            long ql = PanJson.AsLong(PanJson.GetPath(kv.Value, "limit"));
                            if (ql <= 0)
                                continue;
                            total += ql;
                            used += PanJson.AsLong(PanJson.GetPath(kv.Value, "usage"));
                        }
                    }
                }

                return new PanSpaceInfo { Used = used, Total = total };
            }
            catch (Exception ex)
            {
                // 容量失败勿让卡片报错：返 0 显示"未知"，原因记 _lastError（同阿里 GetSpaceAsync），
                // 验证登录态可见线索。
                _lastError = "容量获取失败：" + (ex.Message ?? "");
                return new PanSpaceInfo();
            }
        }

        // ---- HTTP ----

        /// <summary>取链/文件详情请求的公共查询参数（实测必需 device_id）。</summary>
        private Dictionary<string, string> FileQuery()
        {
            return new Dictionary<string, string>
            {
                { XunleiConstants.DeviceIdParam, _deviceId },
                { XunleiConstants.ClientIdParam, ResolveClientId() },
            };
        }

        /// <summary>取直链（GET /drive/v1/files/{file_id}）专用的查询参数。</summary>
        private Dictionary<string, string> FileDetailQuery()
        {
            var q = FileQuery();
            q["_magic"] = "2021";
            q["usage"] = "PLAY";
            q["thumbnail_size"] = "SIZE_LARGE";
            q["with"] = "[\"hdr10\",\"subtitle_files\",\"task\",\"public_share_tag\"]";
            return q;
        }

        /// <summary>取单个文件的详情（内含直链）。</summary>
        private async Task<object> FetchFileDetailAsync(string fid, CancellationToken cancel)
        {
            string url = _apiBase + "/drive/v1/files/" + Uri.EscapeDataString(fid);

            object res = await GetJsonAsync(url, FileDetailQuery(), cancel).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(ExtractDownloadUrl(res)))
                return res;

            // usage=PLAY 无链→退回无加速参数写法
            return await GetJsonAsync(url, FileQuery(), cancel).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try { _http.Dispose(); } catch { /* Client / Handler 释放失败没有补救动作，Dispose 不应抛。 */ }
            try { _handler.Dispose(); } catch { /* 同上：Handler 释放失败无补救。 */ }
        }
    }
}

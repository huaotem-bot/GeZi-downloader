// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Providers.Shared;

namespace GeZi.Providers.C139
{
    /// <summary>中国移动云盘客户端。个人云明文+渠道头+mcloud-sign；分享走 AES 加密通道。</summary>
    public sealed class C139Client : IPanProvider, IPanLoginStateSource, IPanShareSaver, IPanLegacyTempCleaner
    {
        private readonly HttpClient _http;
        private readonly HttpClientHandler _handler;
        private readonly string _cookieHeader;
        private readonly Dictionary<string, string> _cookies;
        private readonly string _authorization;
        private readonly string _account;
        private readonly string _nick;
        private string _lastError = "";
        private PanLoginState _loginState = PanLoginState.Unknown("尚未校验");
        private readonly Dictionary<string, string> _sharePasscodes =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _disposed;

        public C139Client(string cookie)
        {
            _cookieHeader = cookie ?? "";
            _cookies = C139Identity.ParseCookies(_cookieHeader);
            C139Identity.TryResolveAuthorization(_cookies, out _authorization);
            _account = C139Identity.ExtractAccount(_authorization);
            _nick = C139Identity.NickOf(_cookies);

            _handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                MaxConnectionsPerServer = 16,
            };
            NetworkOptions.ApplyTo(_handler);
            _http = new HttpClient(_handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        public PanKind Kind { get { return PanKind.C139; } }
        public string DisplayName { get { return "移动云盘"; } }
        public PanCapabilities Capabilities { get { return PanProviderRegistry.CapabilitiesOf(PanKind.C139); } }
        public bool IsLoggedIn { get { return !string.IsNullOrEmpty(_authorization); } }
        public string AccountName { get { return _nick; } }
        public string AccountId { get { return _account; } }
        public string AvatarUrl { get { return ""; } }
        public string LastError { get { return _lastError; } }
        public PanLoginState LoginState { get { return _loginState; } }

        private static DateTime BeijingNow { get { return DateTime.UtcNow.AddHours(8); } }

        // ---------------- 个人云（明文 + 渠道头 + sign） ----------------

        private async Task<object> PostPersonalAsync(string path, Dictionary<string, object> body,
            bool withCookieSkey, CancellationToken cancel)
        {
            string plain = PanJson.Serialize(body);
            var req = new HttpRequestMessage(HttpMethod.Post, C139Constants.PersonalBase + path);
            req.Content = new StringContent(plain, Encoding.UTF8, "application/json");
            req.Headers.TryAddWithoutValidation("User-Agent", C139Constants.PcUserAgent);
            req.Headers.TryAddWithoutValidation("Authorization", _authorization);
            req.Headers.TryAddWithoutValidation("mcloud-sign",
                C139Crypto.SignHeader(plain, BeijingNow, C139Crypto.NewRandom16()));
            req.Headers.TryAddWithoutValidation("x-yun-channel-source", C139Constants.ChannelSource);
            req.Headers.TryAddWithoutValidation("x-yun-app-channel", C139Constants.ChannelSource);
            req.Headers.TryAddWithoutValidation("x-huawei-channelSrc", C139Constants.ChannelSource);
            req.Headers.TryAddWithoutValidation("mcloud-version", C139Constants.McloudVersion);
            req.Headers.TryAddWithoutValidation("mcloud-client", C139Constants.McloudClient);
            req.Headers.TryAddWithoutValidation("mcloud-channel", C139Constants.McloudChannel);
            req.Headers.TryAddWithoutValidation("mcloud-route", C139Constants.McloudRoute);
            req.Headers.TryAddWithoutValidation("x-yun-module-type", C139Constants.ModuleType);
            req.Headers.TryAddWithoutValidation("x-yun-api-version", C139Constants.ApiVersion);
            req.Headers.TryAddWithoutValidation("x-yun-svc-type", C139Constants.SvcType);
            req.Headers.TryAddWithoutValidation("x-SvcType", C139Constants.SvcType);
            req.Headers.TryAddWithoutValidation("caller", "web");
            req.Headers.TryAddWithoutValidation("x-inner-ntwk", "2");
            req.Headers.TryAddWithoutValidation("CMS-DEVICE", "default");
            req.Headers.TryAddWithoutValidation("x-m4c-src", C139Constants.M4cSrc);
            req.Headers.TryAddWithoutValidation("x-m4c-caller", C139Constants.M4cCaller);
            req.Headers.TryAddWithoutValidation("X-Deviceinfo", C139Constants.DeviceInfo);
            req.Headers.TryAddWithoutValidation("x-yun-client-info", C139Constants.ClientInfo);
            req.Headers.TryAddWithoutValidation("INNER-HCY-ROUTER-HTTPS", "1");
            req.Headers.TryAddWithoutValidation("Origin", C139Constants.Origin);
            req.Headers.TryAddWithoutValidation("Referer", C139Constants.Referer);
            if (withCookieSkey)
            {
                req.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
                string skey;
                if (_cookies.TryGetValue("skey", out skey))
                    req.Headers.TryAddWithoutValidation("mcloud-skey", skey);
            }
            return await SendAndParseAsync(req, cancel);
        }

        private async Task<object> SendAndParseAsync(HttpRequestMessage req, CancellationToken cancel)
        {
            HttpResponseMessage resp = await _http.SendAsync(req, cancel);
            string text = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                throw new QuarkApiException("HTTP " + (int)resp.StatusCode, null, null, (int)resp.StatusCode);
            object obj = PanJson.Deserialize(text);
            if (obj == null)
                throw new QuarkApiException("响应不是 JSON（会话可能已过期）", "401", null, (int)resp.StatusCode);
            string code = PanJson.AsString(PanJson.Get(obj, "code"))
                          ?? PanJson.AsString(PanJson.Get(obj, "resultCode"));
            if (!C139Rules.IsSuccess(code))
            {
                string desc = PanJson.AsString(PanJson.Get(obj, "desc"))
                              ?? PanJson.AsString(PanJson.Get(obj, "message")) ?? ("业务码 " + code);
                throw new QuarkApiException(desc, code, null, (int)resp.StatusCode);
            }
            return obj;
        }

        // ---------------- 分享（AES 通道） ----------------

        private Task<object> PostShareAsync(string path, string reqKey,
            Dictionary<string, object> inner, bool authenticated, CancellationToken cancel)
        {
            var envelope = new Dictionary<string, object> { { reqKey, inner } };
            return PostShareEnvelopeAsync(path, envelope, authenticated, cancel);
        }

        private async Task<object> PostShareEnvelopeAsync(string path,
            Dictionary<string, object> envelope, bool authenticated, CancellationToken cancel)
        {
            string plain = PanJson.Serialize(envelope);
            string body = C139Crypto.EncryptShare(plain);
            var req = new HttpRequestMessage(HttpMethod.Post, C139Constants.ShareBase + path);
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            req.Headers.TryAddWithoutValidation("User-Agent", C139Constants.MobileUserAgent);
            req.Headers.TryAddWithoutValidation("hcy-cool-flag", "1");
            req.Headers.TryAddWithoutValidation("x-deviceinfo", C139Constants.ShareDeviceInfo);
            req.Headers.TryAddWithoutValidation("x-huawei-channelsrc", C139Constants.ShareChannelSrc);
            req.Headers.TryAddWithoutValidation("x-mm-source", C139Constants.ShareMmSource);
            req.Headers.TryAddWithoutValidation("Origin", C139Constants.Origin);
            req.Headers.TryAddWithoutValidation("Referer", C139Constants.Referer);
            if (authenticated)
            {
                // 2026-12-22：mcloud-sign 签的是**实际发送的密文 body**（不是明文），
                // 原来拿明文签名，dlFromOutLinkV3 鉴权不过导致分享取链失败。
                req.Headers.TryAddWithoutValidation("Authorization", _authorization);
                req.Headers.TryAddWithoutValidation("mcloud-sign",
                    C139Crypto.SignHeader(body, BeijingNow, C139Crypto.NewRandom16()));
                string skey;
                if (_cookies.TryGetValue("skey", out skey) && !string.IsNullOrEmpty(skey))
                    req.Headers.TryAddWithoutValidation("mcloud-skey", skey);
                string authToken;
                if (_cookies.TryGetValue("auth_token", out authToken) && !string.IsNullOrEmpty(authToken))
                    req.Headers.TryAddWithoutValidation("x-m4c-token", authToken);
                string encAccount;
                if (_cookies.TryGetValue("ORCHES-I-ACCOUNT-ENCRYPT", out encAccount) && !string.IsNullOrEmpty(encAccount))
                    req.Headers.TryAddWithoutValidation("x-m4c-account", encAccount);
            }
            HttpResponseMessage resp = await _http.SendAsync(req, cancel);
            string text = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                throw new QuarkApiException("HTTP " + (int)resp.StatusCode, null, null, (int)resp.StatusCode);
            string decoded = C139Crypto.DecryptShare(text);
            object obj = PanJson.Deserialize(decoded ?? text);
            if (obj == null)
                throw new QuarkApiException("分享响应无法解析", "9530", null, (int)resp.StatusCode);
            string code = PanJson.AsString(PanJson.Get(obj, "resultCode"))
                          ?? PanJson.AsString(PanJson.Get(obj, "code"));
            bool ok = C139Rules.IsSuccess(code) || PanJson.AsBool(PanJson.Get(obj, "success"));
            if (!ok)
            {
                string desc = PanJson.AsString(PanJson.Get(obj, "desc")) ?? ("业务码 " + code);
                throw new QuarkApiException(desc, code, null, (int)resp.StatusCode);
            }
            return PanJson.Get(obj, "data") ?? obj;
        }

        private async Task<string> SharePasscodeAsync(PanShareRef shareRef, CancellationToken cancel)
        {
            if (shareRef.HasPasscode)
                return shareRef.Passcode;
            string cached;
            if (_sharePasscodes.TryGetValue(shareRef.ShareId, out cached))
                return cached;
            var inner = new Dictionary<string, object>
            {
                { "linkID", shareRef.ShareId }, { "isPasswd", 1 }, { "account", "" },
            };
            object data = await PostShareAsync("/IOutLink/getOutLinkGeneral",
                "getOutLinkGeneralReq", inner, false, cancel);
            object general = PanJson.GetPath(data, "getOutLinkGeneralResp", "outLinkGeneral");
            object[] arr = PanJson.AsArray(general);
            string pwd = arr != null && arr.Length > 0
                ? PanJson.AsString(PanJson.Get(arr[0], "passwd")) ?? ""
                : "";
            _sharePasscodes[shareRef.ShareId] = pwd;
            return pwd;
        }

        // ---------------- IPanProvider ----------------

        public async Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default)
        {
            string pwd = await SharePasscodeAsync(shareRef, cancel);
            var list = new List<PanFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int bNum = 1;
            while (bNum <= 20000)
            {
                var inner = new Dictionary<string, object>
                {
                    { "account", "" },
                    { "linkID", shareRef.ShareId },
                    { "passwd", pwd },
                    { "caSrt", 1 }, { "coSrt", 1 }, { "srtDr", 0 },
                    { "pCaID", C139Rules.NormalizeShareParentId(parentFid) },
                    { "bNum", bNum }, { "eNum", bNum + 199 },
                };
                object data = await PostShareAsync("/IOutLink/getOutLinkInfoV6",
                    "getOutLinkInfoReq", inner, false, cancel);
                object resp = PanJson.Get(data, "getOutLinkInfoResp") ?? data;
                List<PanFileEntry> page = C139Rules.MergeShareEntries(
                    PanJson.Get(resp, "caLst"), PanJson.Get(resp, "coLst"));
                int added = 0;
                foreach (var e in page)
                    if (seen.Add(e.Fid))
                    {
                        list.Add(e);
                        added++;
                    }
                if (added == 0 || page.Count == 0)
                    break;
                bNum += 200;
            }
            return list;
        }

        /// <summary>默认转存路线：139 分享先转存到个人云临时目录，再走个人云 /file/getDownloadUrl 取链。</summary>
        public async Task<IReadOnlyList<DownloadLink>> SaveShareAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "分享转存");
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();
            (string tempId, string tempName) = await CreateTempFolderAsync(cancel).ConfigureAwait(false);
            try
            {
                var contentInfoList = new List<string>();
                var catalogInfoList = new List<string>();
                foreach (var f in files)
                {
                    if (f.IsDir) catalogInfoList.Add(f.Fid);
                    else contentInfoList.Add("/" + f.Fid);
                }
                var common = new Dictionary<string, object>
                {
                    { "account", _account }, { "accountType", 1 },
                };
                var req = new Dictionary<string, object>
                {
                    { "createOuterLinkBatchOprTaskReq", new Dictionary<string, object>
                        {
                            { "msisdn", _account },
                            { "ownerAccount", "" },
                            { "taskType", 1 },
                            { "taskInfo", new Dictionary<string, object>
                                {
                                    { "contentInfoList", contentInfoList },
                                    { "catalogInfoList", catalogInfoList },
                                    { "newCatalogID", tempId },
                                    { "linkID", shareRef.ShareId },
                                    { "newCatalogName", tempName },
                                    { "needPassword", true },
                                }
                            },
                            { "linkID", shareRef.ShareId },
                            { "needPassword", true },
                        }
                    },
                    { "commonAccountInfo", common },
                };
                object data = await PostShareEnvelopeAsync(
                    "/IBatchOprTask/createOuterLinkBatchOprTask", req, true, cancel).ConfigureAwait(false);
                string taskId = PanJson.AsString(PanJson.Get(data, "taskID"))
                                ?? PanJson.AsString(PanJson.GetPath(data, "data", "taskID")) ?? "";
                if (string.IsNullOrEmpty(taskId))
                    throw new QuarkApiException("139 转存未返回任务 ID", "empty");

                var rstIds = new Dictionary<string, string>(StringComparer.Ordinal);
                bool done = false;
                for (int i = 0; i < C139Constants.TaskPollMax; i++)
                {
                    var q = new Dictionary<string, object>
                    {
                        { "queryBatchOprTaskDetailReq", new Dictionary<string, object>
                            {
                                { "taskID", taskId },
                                { "msisdn", _account },
                                { "commonAccountInfo", common },
                            }
                        },
                        { "commonAccountInfo", common },
                    };
                    object qd = await PostShareEnvelopeAsync(
                        "/IBatchOprTask/queryBatchOprTaskDetail", q, true, cancel).ConfigureAwait(false);
                    object task = PanJson.Get(qd, "batchOprTask")
                                  ?? PanJson.GetPath(qd, "data", "batchOprTask");
                    string status = PanJson.AsString(PanJson.Get(task, "taskStatus")) ?? "";
                    int statusNum = PanJson.AsInt(PanJson.Get(task, "taskStatus"));
                    long progress = PanJson.AsLong(PanJson.Get(task, "progress"));
                    if (status == "3" || status == "4" || status == "5" || statusNum == 3
                        || statusNum == 4 || statusNum == 5
                        || status == "failed" || status == "error")
                        throw new QuarkApiException("139 转存任务失败（" + (status == "" ? statusNum.ToString() : status) + "）", "taskfail");
                    if ((statusNum == 2 && progress >= 100) || status == "succeed" || status == "success")
                    {
                        object[] entries = PanJson.AsArray(PanJson.GetPath(qd, "contentList", "idRspInfo"))
                                           ?? PanJson.AsArray(PanJson.GetPath(qd, "data", "contentList", "idRspInfo"))
                                           ?? new object[0];
                        foreach (object e in entries)
                        {
                            string reason = PanJson.AsString(PanJson.Get(e, "reason")) ?? "";
                            if (reason != "0" && reason != "0000")
                                throw new QuarkApiException("139 部分文件转存失败（reason=" + reason + "）", "partial");
                            string src = PanJson.AsString(PanJson.Get(e, "srcId")) ?? "";
                            string rst = PanJson.AsString(PanJson.Get(e, "rstId")) ?? "";
                            if (!string.IsNullOrEmpty(src) && !string.IsNullOrEmpty(rst))
                                rstIds[src] = rst;
                        }
                        done = true;
                        break;
                    }
                    await Task.Delay(C139Constants.TaskPollMs, cancel).ConfigureAwait(false);
                }
                if (!done || rstIds.Count == 0)
                    throw new QuarkApiException("139 转存任务超时或未返回文件 ID", "timeout");

                var links = new List<DownloadLink>();
                foreach (var f in files)
                {
                    if (f.IsDir) continue;
                    string rst;
                    if (!rstIds.TryGetValue(f.Fid, out rst) || string.IsNullOrEmpty(rst))
                        throw new QuarkApiException("139 转存未确认文件「" + f.Name + "」", "partial");
                    object res = await PostPersonalAsync("/file/getDownloadUrl",
                        new Dictionary<string, object> { { "fileId", rst } }, false, cancel).ConfigureAwait(false);
                    object d = PanJson.Get(res, "data");
                    string url = PanJson.AsString(PanJson.Get(d, "url"))
                                 ?? PanJson.AsString(PanJson.Get(d, "downloadUrl"));
                    if (string.IsNullOrEmpty(url))
                        throw new QuarkApiException("139 转存后未返回下载地址", "empty");
                    links.Add(new DownloadLink
                    {
                        Fid = f.Fid,
                        DownloadUrl = url,
                        Name = f.Name,
                        Size = f.Size > 0 ? f.Size : PanJson.AsLong(PanJson.Get(d, "size")),
                        StoredId = tempId,
                        StoredFileId = rst,
                    });
                }
                return links;
            }
            catch
            {
                try { await DeleteFilesAsync(new List<string> { tempId }, CancellationToken.None).ConfigureAwait(false); }
                catch { /* 转存失败时清理临时目录；清理失败不盖住原始错误。 */ }
                throw;
            }
        }

        private async Task<(string id, string name)> CreateTempFolderAsync(CancellationToken cancel)
        {
            string rootId = "";
            try
            {
                IReadOnlyList<QuarkFileEntry> root = await ListOwnDirAsync("0", cancel).ConfigureAwait(false);
                foreach (QuarkFileEntry e in root)
                {
                    if (e.IsDir && string.Equals(e.Name, C139Rules.TempRootFolderName, StringComparison.Ordinal))
                    {
                        rootId = e.Fid;
                        break;
                    }
                }
            }
            catch (QuarkApiException)
            {
                // 列根目录失败不阻断转存：下面仍会尝试建 GeZi；最坏残留一个空目录。
            }
            if (string.IsNullOrEmpty(rootId))
                rootId = await CreateFolderAsync(null, C139Rules.TempRootFolderName, cancel).ConfigureAwait(false);

            string name = "t_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string id = await CreateFolderAsync(rootId, name, cancel).ConfigureAwait(false);
            return (id, name);
        }

        private async Task<string> CreateFolderAsync(string parentId, string name, CancellationToken cancel)
        {
            string[] parents = string.IsNullOrEmpty(parentId) ? new[] { "/", "root" } : new[] { parentId };
            for (int i = 0; i < parents.Length; i++)
            {
                string parent = parents[i];
                try
                {
                    object res = await PostPersonalAsync("/file/create", new Dictionary<string, object>
                    {
                        { "parentFileId", parent },
                        { "name", name },
                        { "description", "" },
                        { "type", "folder" },
                        { "fileRenameMode", "force_rename" },
                    }, false, cancel).ConfigureAwait(false);
                    object d = PanJson.Get(res, "data");
                    string id = PanJson.AsString(PanJson.Get(d, "fileId"))
                                ?? PanJson.AsString(PanJson.Get(res, "fileId")) ?? "";
                    if (!string.IsNullOrEmpty(id))
                        return id;
                }
                catch (QuarkApiException) when (i < parents.Length - 1)
                {
                    // 根目录 id 两种口径（"/" 与 "root"）都试。
                }
            }
            throw new QuarkApiException("139 临时目录创建失败", "empty");
        }

        public async Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "分享取直链");
            var links = new List<DownloadLink>();
            foreach (var f in files)
            {
                var inner = new Dictionary<string, object>
                {
                    { "account", _account },
                    { "linkID", shareRef.ShareId },
                    { "coIDLst", new Dictionary<string, object> { { "item", new[] { f.Fid } } } },
                    { "commonAccountInfo", new Dictionary<string, object>
                        { { "account", _account }, { "accountType", 1 } } },
                };
                object data = await PostShareAsync("/IOutLink/dlFromOutLinkV3",
                    "dlFromOutLinkReqV3", inner, true, cancel);
                string url = PanJson.AsString(PanJson.Get(data, "redrUrl"));
                if (string.IsNullOrEmpty(url))
                    throw new QuarkApiException("分享未返回直链（redrUrl 为空）", "empty");
                links.Add(new DownloadLink
                {
                    Fid = f.Fid,
                    DownloadUrl = url,
                    Name = string.IsNullOrEmpty(f.Name)
                        ? (PanJson.AsString(PanJson.Get(data, "coName")) ?? f.Fid)
                        : f.Name,
                    Size = f.Size > 0 ? f.Size : PanJson.AsLong(PanJson.Get(data, "coSize")),
                });
            }
            return links;
        }

        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "取直链");
            var links = new List<DownloadLink>();
            foreach (var f in files)
            {
                object res = await PostPersonalAsync("/file/getDownloadUrl",
                    new Dictionary<string, object> { { "fileId", f.Fid } }, false, cancel);
                object data = PanJson.Get(res, "data");
                string url = PanJson.AsString(PanJson.Get(data, "url"))
                             ?? PanJson.AsString(PanJson.Get(data, "downloadUrl"));
                if (string.IsNullOrEmpty(url))
                    throw new QuarkApiException("未返回下载地址", "empty");
                links.Add(new DownloadLink
                {
                    Fid = f.Fid,
                    DownloadUrl = url,
                    Name = f.Name,
                    Size = f.Size > 0 ? f.Size : PanJson.AsLong(PanJson.Get(data, "size")),
                });
            }
            return links;
        }

        public async Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default)
        {
            await DeleteFilesAsync(storedIds, cancel);
        }

        public async Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default)
        {
            if (fileIds == null || fileIds.Count == 0)
                return;
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "删除/清理");
            object res = await PostPersonalAsync("/recyclebin/batchTrash",
                new Dictionary<string, object> { { "fileIds", fileIds } }, false, cancel);
            string taskId = PanJson.AsString(PanJson.GetPath(res, "data", "taskId"));
            if (!string.IsNullOrEmpty(taskId))
                await WaitTaskAsync(taskId, cancel);
        }

        private async Task WaitTaskAsync(string taskId, CancellationToken cancel)
        {
            for (int i = 0; i < C139Constants.TaskPollMax; i++)
            {
                object res = await PostPersonalAsync("/task/get",
                    new Dictionary<string, object> { { "taskId", taskId } }, false, cancel);
                object info = PanJson.GetPath(res, "data", "taskInfo");
                string status = PanJson.AsString(PanJson.Get(info, "status"));
                long progress = PanJson.AsLong(PanJson.Get(info, "progress"));
                if (C139Rules.TaskFinished(status, progress))
                    return;
                if (C139Rules.TaskFailed(status))
                    throw new QuarkApiException("异步任务失败：" + status, status);
                await Task.Delay(C139Constants.TaskPollMs, cancel);
            }
            throw new QuarkApiException("异步任务超时未完成", "timeout");
        }

        public async Task<IReadOnlyList<QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "浏览我的网盘");
            var list = new List<QuarkFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string cursor = null;
            // 根目录两种口径（"/" 与 "root"）都试：界面传 "0"/"root" 也归一化到根。
            string parent = string.IsNullOrEmpty(parentId) ? "/" : parentId;
            bool rootLike = parent == "0" || parent == "root" || parent == "/";
            if (rootLike)
                parent = "/";
            bool rootRetried = false;
            for (int page = 0; page < 100; page++)
            {
                var body = new Dictionary<string, object>
                {
                    { "pageInfo", new Dictionary<string, object>
                        { { "pageSize", 100 }, { "pageCursor", cursor } } },
                    { "orderBy", "updated_at" },
                    { "orderDirection", "DESC" },
                    { "parentFileId", parent },
                    { "imageThumbnailStyleList", new[] { "Small", "Large" } },
                };
                object res;
                try
                {
                    res = await PostPersonalAsync("/file/list", body, false, cancel);
                }
                catch (QuarkApiException ex)
                {
                    // 根目录 id 两份参考不一致（"/" vs "root"）：首页失败且非登录问题时换另一种试一次。
                    if (!rootRetried && page == 0 && rootLike
                        && !C139Rules.IsLoginExpiredCode(PanJson.AsString(ex.Code)))
                    {
                        rootRetried = true;
                        parent = parent == "/" ? "root" : "/";
                        page--;
                        continue;
                    }
                    throw;
                }
                object data = PanJson.Get(res, "data");
                foreach (object o in PanJson.AsArray(PanJson.Get(data, "items")) ?? new object[0])
                {
                    PanFileEntry e = C139Rules.MapOwnEntry(o);
                    if (string.IsNullOrEmpty(e.Fid) || !seen.Add(e.Fid))
                        continue;
                    list.Add(new QuarkFileEntry
                    {
                        Fid = e.Fid, Name = e.Name, Size = e.Size, IsDir = e.IsDir, Token = e.Token,
                        ModifiedAtUtc = e.ModifiedAtUtc,
                    });
                }
                string next = PanJson.AsString(PanJson.Get(data, "nextPageCursor"));
                if (C139Rules.CursorEnded(next) || next == cursor)
                    break;
                cursor = next;
            }
            return list;
        }

        public async Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default)
        {
            if (!IsLoggedIn)
                return new PanSpaceInfo();
            try
            {
                string udId;
                _cookies.TryGetValue("ud_id", out udId);
                var req = new HttpRequestMessage(HttpMethod.Post,
                    C139Constants.UserBase + "/user/disk/quota/detail");
                string plain = PanJson.Serialize(new Dictionary<string, object>
                    { { "userDomainId", udId ?? "" } });
                req.Content = new StringContent(plain, Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", C139Constants.PcUserAgent);
                req.Headers.TryAddWithoutValidation("Authorization", _authorization);
                req.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
                string skey;
                if (_cookies.TryGetValue("skey", out skey))
                    req.Headers.TryAddWithoutValidation("mcloud-skey", skey);
                req.Headers.TryAddWithoutValidation("mcloud-sign",
                    C139Crypto.SignHeader(plain, BeijingNow, C139Crypto.NewRandom16()));
                req.Headers.TryAddWithoutValidation("Referer", C139Constants.Referer);
                object res = await SendAndParseAsync(req, cancel);
                object data = PanJson.Get(res, "data") ?? res;
                // 容量单位是 MB。
                const long Mb = 1024L * 1024L;
                return new PanSpaceInfo
                {
                    Total = PanJson.AsLong(PanJson.Get(data, "diskSize")) * Mb,
                    Used = PanJson.AsLong(PanJson.Get(data, "usedSize")) * Mb,
                };
            }
            catch (QuarkApiException ex)
            {
                _lastError = ex.Message;
                return new PanSpaceInfo();
            }
        }

        public async Task<(bool ok, string nick)> ValidateAsync(CancellationToken cancel = default)
        {
            if (!IsLoggedIn)
            {
                _loginState = PanLoginState.Expired("没有可用 Cookie（authorization 缺失）");
                _lastError = _loginState.Reason;
                return (false, "");
            }
            try
            {
                await PostPersonalAsync("/file/list", new Dictionary<string, object>
                {
                    { "pageInfo", new Dictionary<string, object>
                        { { "pageSize", 1 }, { "pageCursor", null } } },
                    { "parentFileId", "/" },
                }, false, cancel);
                _loginState = PanLoginState.Ok(_nick);
                _lastError = "";
                return (true, _nick);
            }
            catch (Exception ex)
            {
                _loginState = PanLoginClassifier.FromC139Exception(ex);
                _lastError = _loginState.Reason;
                return (false, "");
            }
        }

        public async Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default)
        {
            try
            {
                var inner = new Dictionary<string, object>
                {
                    { "linkID", shareRef.ShareId }, { "isPasswd", 1 }, { "account", "" },
                };
                await PostShareAsync("/IOutLink/getOutLinkGeneral",
                    "getOutLinkGeneralReq", inner, false, cancel);
                return new ShareProbeResult { Status = ShareProbeStatus.Alive };
            }
            catch (QuarkApiException ex)
            {
                if (C139Rules.IsPasscodeError(PanJson.AsString(ex.Code)))
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "需要提取码或提取码不正确，暂时判断不了",
                    };
                return ShareProbeClassifier.FromApiException(ex, DisplayName);
            }
            catch (Exception ex)
            {
                return new ShareProbeResult
                {
                    Status = ShareProbeStatus.Unknown,
                    Reason = "网络没通：" + ex.Message,
                };
            }
        }

        public async Task<int> PurgeLegacyTempFoldersAsync(CancellationToken cancel = default)
        {
            if (!IsLoggedIn) return 0;
            IReadOnlyList<QuarkFileEntry> root;
            try { root = await ListOwnDirAsync("0", cancel).ConfigureAwait(false); }
            catch (QuarkApiException) { return 0; }
            var ids = new List<string>();
            foreach (QuarkFileEntry e in root)
            {
                if (e.IsDir && !string.IsNullOrEmpty(e.Name)
                    && e.Name.StartsWith("GeZi临时转存_", StringComparison.Ordinal))
                    ids.Add(e.Fid);
            }
            if (ids.Count == 0) return 0;
            await CleanupStoredAsync(ids, cancel).ConfigureAwait(false);
            return ids.Count;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _http.Dispose();
            _handler.Dispose();
        }
    }
}
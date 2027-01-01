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

namespace GeZi.Providers.Tianyi
{
    /// <summary>天翼云盘客户端（首期 Cookie 导入登录，主站 cloud.189.cn/api 通道）。</summary>
    public sealed class TianyiClient : IPanProvider, IPanLoginStateSource, IPanShareSaver, IPanLegacyTempCleaner
    {
        private const string ApiBase = "https://cloud.189.cn/api/";
        private const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
            + "(KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
        private const string RootFolder = "-11";

        /// <summary>2026-12-26：天翼服务端会在响应里轮换 COOKIE_LOGIN_USER/JSESSIONID（Set-Cookie），
        /// 不写回旧 Cookie 很快 InvalidSessionKey（实测登录后 13 分钟就作废）。回调参数是合并后的新 Cookie 串。</summary>
        public static Action<string> CookieUpdated;

        private readonly HttpClient _http;
        private readonly HttpClientHandler _handler;
        private string _cookie;
        private readonly bool _hasLogin;
        private readonly Dictionary<string, string> _shareCookies =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private string _lastError = "";
        private PanLoginState _loginState = PanLoginState.Unknown("尚未校验");
        private bool _disposed;

        public TianyiClient(string cookie)
        {
            _cookie = cookie ?? "";
            _hasLogin = _cookie.IndexOf("COOKIE_LOGIN_USER=", StringComparison.OrdinalIgnoreCase) >= 0
                        || _cookie.IndexOf("LOGIN_USER=", StringComparison.OrdinalIgnoreCase) >= 0;
            _handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,   // 3xx = 会话过期，不能跟跳
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                MaxConnectionsPerServer = 16,
            };
            NetworkOptions.ApplyTo(_handler);
            // 2026-12-26：登录窗口禁 IPv6 走 IPv4，API 也必须走 IPv4，否则天翼 check ip error（登录 IP 与请求 IP 不一致）。
            NetworkOptions.ForceIPv4For("cloud.189.cn");
            _http = new HttpClient(_handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        public PanKind Kind { get { return PanKind.Tianyi; } }
        public string DisplayName { get { return "天翼云盘"; } }
        public PanCapabilities Capabilities { get { return PanProviderRegistry.CapabilitiesOf(PanKind.Tianyi); } }
        public bool IsLoggedIn { get { return _hasLogin; } }
        public string AccountName { get { return _lastError == "" ? _nick : ""; } }
        public string AccountId { get { return _userId; } }
        public string AvatarUrl { get { return ""; } }
        public string LastError { get { return _lastError; } }
        public PanLoginState LoginState { get { return _loginState; } }

        private string _nick = "";
        private string _userId = "";

        private string CookieHeader()
        {
            if (_shareCookies.Count == 0)
                return _cookie;
            var sb = new StringBuilder(_cookie);
            foreach (var kv in _shareCookies)
                sb.Append("; ").Append(kv.Key).Append('=').Append(kv.Value);
            return sb.ToString();
        }

        private async Task<object> RequestAsync(string path, string query, string formBody,
            CancellationToken cancel)
        {
            string url = ApiBase + path + ".action"
                + (string.IsNullOrEmpty(query) ? "?" : "?" + query + "&")
                + "noCache=" + (DateTime.UtcNow.Ticks / 10);
            var req = new HttpRequestMessage(string.IsNullOrEmpty(formBody) ? HttpMethod.Get : HttpMethod.Post, url);
            if (!string.IsNullOrEmpty(formBody))
                req.Content = new StringContent(formBody, Encoding.UTF8, "application/x-www-form-urlencoded");
            req.Headers.TryAddWithoutValidation("User-Agent", Ua);
            req.Headers.TryAddWithoutValidation("Accept", "application/json;charset=UTF-8");
            req.Headers.TryAddWithoutValidation("Sign-Type", "1");
            req.Headers.TryAddWithoutValidation("Referer", "https://cloud.189.cn/web/");
            req.Headers.TryAddWithoutValidation("Origin", "https://cloud.189.cn");
            req.Headers.TryAddWithoutValidation("Cookie", CookieHeader());
            HttpResponseMessage resp = await _http.SendAsync(req, cancel);
            AcceptSetCookies(resp);
            int status = (int)resp.StatusCode;
            if (status == 401 || (status >= 300 && status < 400))
                throw new QuarkApiException("天翼会话已过期（重定向/401）", "InvalidSessionKey", null, status);
            string text = await resp.Content.ReadAsStringAsync();
            object obj = PanJson.Deserialize(text);
            if (obj == null)
                throw new QuarkApiException("天翼响应不是 JSON", "InvalidSessionKey", null, status);
            string code = PanJson.AsString(PanJson.Get(obj, "res_code"))
                          ?? PanJson.AsString(PanJson.Get(obj, "errorCode"))
                          ?? PanJson.AsString(PanJson.Get(obj, "code")) ?? "";
            bool ok = code == "" || code == "0" || code == "Success" || code == "success";
            if (PanJson.Get(obj, "success") is bool sb && !sb)
                ok = false;
            if (!ok)
            {
                string msg = PanJson.AsString(PanJson.Get(obj, "res_message"))
                             ?? PanJson.AsString(PanJson.Get(obj, "errorMsg"))
                             ?? PanJson.AsString(PanJson.Get(obj, "message")) ?? ("错误码 " + code);
                // 2026-12-26：天翼 COOKIE_LOGIN_USER 绑定登录出口 IP；登录与请求 IP 不一致会返回 check ip error。
                if (msg.IndexOf("check ip error", StringComparison.OrdinalIgnoreCase) >= 0)
                    msg = "天翼登录 IP 与当前请求 IP 不一致（" + msg + "），请重新登录（登录与请求需走同一网络出口）";
                throw new QuarkApiException(msg, code, null, status);
            }
            return obj;
        }

        /// <summary>2026-12-26：解析响应 Set-Cookie，把轮换后的 COOKIE_LOGIN_USER / LOGIN_USER / JSESSIONID 合并进当前 Cookie 并通知宿主落盘。</summary>
        private void AcceptSetCookies(HttpResponseMessage resp)
        {
            try
            {
                if (resp == null)
                    return;
                IEnumerable<string> values;
                if (!resp.Headers.TryGetValues("Set-Cookie", out values))
                    return;
                var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string header in values)
                {
                    if (string.IsNullOrEmpty(header))
                        continue;
                    string[] parts = header.Split(';');
                    string pair = parts[0].Trim();
                    int sep = pair.IndexOf('=');
                    if (sep <= 0)
                        continue;
                    string name = pair.Substring(0, sep).Trim();
                    string value = pair.Substring(sep + 1).Trim();
                    if (name != "COOKIE_LOGIN_USER" && name != "LOGIN_USER" && name != "JSESSIONID")
                        continue;
                    if (string.IsNullOrEmpty(value))
                        continue;
                    bool deleted = false;
                    string domain = null;
                    foreach (string p in parts)
                    {
                        string t = p.Trim();
                        if (t.StartsWith("max-age=0", StringComparison.OrdinalIgnoreCase))
                        {
                            deleted = true;
                            break;
                        }
                        if (t.StartsWith("domain=", StringComparison.OrdinalIgnoreCase))
                            domain = t.Substring(7).Trim().TrimStart('.').ToLowerInvariant();
                    }
                    if (deleted)
                        continue;
                    // 只接受 cloud.189.cn / 189.cn 域的 Cookie（SSO 等无关域不要提升进 API Cookie）。
                    if (domain != null && domain != "cloud.189.cn" && domain != "189.cn")
                        continue;
                    updates[name] = value;
                }
                if (updates.Count == 0)
                    return;

                var pairs = new List<KeyValuePair<string, string>>();
                var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string seg in (_cookie ?? "").Split(';'))
                {
                    string t = seg.Trim();
                    if (t.Length == 0)
                        continue;
                    int eq = t.IndexOf('=');
                    if (eq <= 0)
                        continue;
                    string k = t.Substring(0, eq).Trim();
                    string v = t.Substring(eq + 1).Trim();
                    if (index.ContainsKey(k))
                        continue;
                    index[k] = pairs.Count;
                    pairs.Add(new KeyValuePair<string, string>(k, v));
                }
                foreach (var kv in updates)
                {
                    int pos;
                    if (index.TryGetValue(kv.Key, out pos))
                        pairs[pos] = new KeyValuePair<string, string>(kv.Key, kv.Value);
                    else
                    {
                        index[kv.Key] = pairs.Count;
                        pairs.Add(kv);
                    }
                }
                var sb = new StringBuilder();
                foreach (var kv in pairs)
                {
                    if (sb.Length > 0)
                        sb.Append("; ");
                    sb.Append(kv.Key).Append('=').Append(kv.Value);
                }
                string merged = sb.ToString();
                if (string.Equals(merged, _cookie, StringComparison.Ordinal))
                    return;
                _cookie = merged;
                var cb = CookieUpdated;
                if (cb != null)
                {
                    try { cb(merged); } catch { /* 落盘失败不影响本次请求 */ }
                }
            }
            catch
            {
                // Set-Cookie 解析失败不影响主流程
            }
        }

        private static bool IsShareInvalid(string code)
        {
            switch (code)
            {
                case "ShareNotFound":
                case "ShareInfoNotFound":
                case "ShareExpired":
                case "ShareExpiredError":
                case "ShareCanceled":
                case "ShareNotFoundFlatDir":
                    return true;
                default:
                    return false;
            }
        }

        private static List<PanFileEntry> MapEntries(object folderList, object fileList)
        {
            var list = new List<PanFileEntry>();
            foreach (object o in PanJson.AsArray(folderList) ?? new object[0])
                list.Add(MapOne(o, true));
            foreach (object o in PanJson.AsArray(fileList) ?? new object[0])
                list.Add(MapOne(o, false));
            return list;
        }

        internal static PanFileEntry MapOne(object o, bool dir)
        {
            string id = PanJson.AsString(PanJson.Get(o, "id"))
                        ?? PanJson.AsString(PanJson.Get(o, "fileId")) ?? "";
            return new PanFileEntry
            {
                Fid = id,
                Name = PanJson.AsString(PanJson.Get(o, "name"))
                       ?? PanJson.AsString(PanJson.Get(o, "fileName")) ?? "",
                Size = PanJson.AsLong(PanJson.Get(o, "size")),
                IsDir = dir,
                Token = id,
                Md5 = PanJson.AsString(PanJson.Get(o, "md5")),
                ModifiedAtUtc = PanTime.FromText(PanJson.Get(o, "lastOpTime")),
            };
        }

        // ---------------- IPanProvider ----------------

        public async Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default)
        {
            object info = await RequestAsync("open/share/getShareInfoByCodeV2",
                "shareCode=" + Uri.EscapeDataString(shareRef.ShareId), null, cancel);
            string shareId = PanJson.AsString(PanJson.Get(info, "shareId")) ?? "";
            bool needCode = PanJson.AsBool(PanJson.Get(info, "needAccessCode"))
                            || PanJson.AsInt(PanJson.Get(info, "shareType")) == 3;
            string accessCode = shareRef.Passcode ?? "";
            if (needCode || string.IsNullOrEmpty(shareId))
            {
                object chk = await RequestAsync("open/share/checkAccessCode",
                    "shareCode=" + Uri.EscapeDataString(shareRef.ShareId)
                    + "&accessCode=" + Uri.EscapeDataString(accessCode), null, cancel);
                shareId = PanJson.AsString(chk) ?? PanJson.AsString(PanJson.Get(chk, "shareId")) ?? shareId;
            }
            if (!string.IsNullOrEmpty(shareId) && !string.IsNullOrEmpty(accessCode))
                _shareCookies["share_" + shareId] = accessCode;

            bool rootLike = string.IsNullOrEmpty(parentFid) || parentFid == "0";
            string fileId = rootLike
                ? PanJson.AsString(PanJson.Get(info, "fileId")) ?? ""
                : parentFid;
            bool isFolder = rootLike
                ? PanJson.AsBool(PanJson.Get(info, "isFolder"))
                : true;
            string shareMode = PanJson.AsString(PanJson.Get(info, "shareMode")) ?? "1";

            var list = new List<PanFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int page = 1; page <= 200; page++)
            {
                string q = "fileId=" + Uri.EscapeDataString(fileId)
                    + (isFolder ? "&shareDirFileId=" + Uri.EscapeDataString(fileId) : "")
                    + "&isFolder=" + (isFolder ? "true" : "false")
                    + "&shareId=" + Uri.EscapeDataString(shareId)
                    + "&shareMode=" + Uri.EscapeDataString(shareMode)
                    + "&accessCode=" + Uri.EscapeDataString(accessCode)
                    + "&pageNum=" + page + "&pageSize=60&iconOption=5"
                    + "&orderBy=lastOpTime&descending=true";
                object res = await RequestAsync("open/share/listShareDir", q, null, cancel);
                object ao = PanJson.Get(res, "fileListAO") ?? res;
                List<PanFileEntry> pageEntries = MapEntries(
                    PanJson.Get(ao, "folderList"), PanJson.Get(ao, "fileList"));
                int added = 0;
                foreach (var e in pageEntries)
                    if (seen.Add(e.Fid))
                    {
                        list.Add(e);
                        added++;
                    }
                long count = PanJson.AsLong(PanJson.Get(ao, "count"));
                if (added == 0 || (count > 0 && list.Count >= count))
                    break;
            }
            return list;
        }

        /// <summary>默认转存路线：天翼分享先转存到临时目录再取链。</summary>
        public Task<IReadOnlyList<DownloadLink>> SaveShareAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            return GetShareDownloadLinksAsync(shareRef, files, cancel);
        }

        private async Task<(string id, string name)> CreateTempFolderAsync(CancellationToken cancel)
        {
            string rootId = "";
            try
            {
                IReadOnlyList<QuarkFileEntry> root = await ListOwnDirAsync(RootFolder, cancel).ConfigureAwait(false);
                foreach (QuarkFileEntry e in root)
                {
                    if (e.IsDir && string.Equals(e.Name, "GeZi", StringComparison.Ordinal))
                    {
                        rootId = e.Fid;
                        break;
                    }
                }
            }
            catch (QuarkApiException)
            {
                // 列根目录失败不阻断转存：下面仍会尝试建 GeZi。
            }
            if (string.IsNullOrEmpty(rootId))
                rootId = await CreateFolderAsync(RootFolder, "GeZi", cancel).ConfigureAwait(false);

            string name = "t_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string id = await CreateFolderAsync(rootId, name, cancel).ConfigureAwait(false);
            return (id, name);
        }

        private async Task<string> CreateFolderAsync(string parentId, string name, CancellationToken cancel)
        {
            object mk = await RequestAsync("open/file/createFolder", null,
                "parentFolderId=" + Uri.EscapeDataString(parentId)
                + "&folderName=" + Uri.EscapeDataString(name), cancel);
            string id = PanJson.AsString(PanJson.Get(mk, "id"))
                        ?? PanJson.AsString(PanJson.GetPath(mk, "data", "id")) ?? "";
            if (string.IsNullOrEmpty(id))
                throw new QuarkApiException("天翼临时目录创建失败", "empty");
            return id;
        }

        public async Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "分享取直链（需转存）");
            // ① 根目录 GeZi 下的随机子目录；② SHARE_SAVE 批量任务；③ 轮询；④ 找副本；⑤ 个人直链；StoredId=临时子目录。
            string tempId = "";
            try
            {
                var temp = await CreateTempFolderAsync(cancel).ConfigureAwait(false);
                tempId = temp.id;

                var infos = new List<object>();
                foreach (var f in files)
                    infos.Add(new Dictionary<string, object>
                    {
                        { "fileId", f.Fid }, { "fileName", f.Name }, { "isFolder", f.IsDir ? 1 : 0 },
                    });
                string shareId = "";
                object info = await RequestAsync("open/share/getShareInfoByCodeV2",
                    "shareCode=" + Uri.EscapeDataString(shareRef.ShareId), null, cancel);
                shareId = PanJson.AsString(PanJson.Get(info, "shareId")) ?? "";
                bool needCode = PanJson.AsBool(PanJson.Get(info, "needAccessCode"))
                                || PanJson.AsInt(PanJson.Get(info, "shareType")) == 3;
                string accessCode = shareRef.Passcode ?? "";
                if (needCode || string.IsNullOrEmpty(shareId))
                {
                    object chk = await RequestAsync("open/share/checkAccessCode",
                        "shareCode=" + Uri.EscapeDataString(shareRef.ShareId)
                        + "&accessCode=" + Uri.EscapeDataString(accessCode), null, cancel);
                    shareId = PanJson.AsString(chk) ?? PanJson.AsString(PanJson.Get(chk, "shareId")) ?? shareId;
                }
                if (!string.IsNullOrEmpty(shareId) && !string.IsNullOrEmpty(accessCode))
                    _shareCookies["share_" + shareId] = accessCode;
                if (string.IsNullOrEmpty(shareId))
                    throw new QuarkApiException("天翼分享未返回 shareId（可能缺少访问码）", "share");

                object task = await RequestAsync("open/batch/createBatchTask", null,
                    "type=SHARE_SAVE&taskInfos=" + Uri.EscapeDataString(PanJson.Serialize(infos))
                    + "&targetFolderId=" + Uri.EscapeDataString(tempId)
                    + "&shareId=" + Uri.EscapeDataString(shareId) + "&copyType=1", cancel);
                string taskId = PanJson.AsString(PanJson.Get(task, "taskId")) ?? "";
                await WaitBatchAsync(taskId, "SHARE_SAVE", files.Count, cancel);

                // 副本可见性轮询：按 name+size 匹配。
                var copies = new List<PanFileEntry>();
                var copyToSrc = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 0; i < 8; i++)
                {
                    IReadOnlyList<QuarkFileEntry> dir = await ListOwnDirAsync(tempId, cancel);
                    copies.Clear();
                    copyToSrc.Clear();
                    foreach (var f in files)
                        foreach (var d in dir)
                            if (!d.IsDir && d.Name == f.Name && (f.Size <= 0 || d.Size == f.Size))
                            {
                                copies.Add(new PanFileEntry
                                {
                                    Fid = d.Fid, Name = d.Name, Size = d.Size, IsDir = false, Token = d.Fid,
                                });
                                if (!copyToSrc.ContainsKey(d.Fid)) copyToSrc[d.Fid] = f.Fid;
                            }
                    if (copies.Count >= files.Count)
                        break;
                    await Task.Delay(800, cancel);
                }
                if (copies.Count < files.Count)
                    throw new QuarkApiException("天翼转存副本未就绪（" + copies.Count + "/" + files.Count + "）", "notready");

                IReadOnlyList<DownloadLink> links = await GetOwnDownloadLinksAsync(copies, cancel);
                foreach (var l in links)
                {
                    string src;
                    if (!string.IsNullOrEmpty(l.Fid) && copyToSrc.TryGetValue(l.Fid, out src))
                    {
                        l.StoredFileId = l.Fid;
                        l.Fid = src;
                    }
                    l.StoredId = tempId;
                }
                return links;
            }
            catch
            {
                if (!string.IsNullOrEmpty(tempId))
                {
                    try { await CleanupStoredAsync(new List<string> { tempId }, CancellationToken.None).ConfigureAwait(false); }
                    catch { /* 转存失败时清理临时目录；清理失败不盖住原始错误。 */ }
                }
                throw;
            }
        }

        private async Task WaitBatchAsync(string taskId, string type, int expectedCount, CancellationToken cancel)
        {
            if (string.IsNullOrEmpty(taskId))
                throw new QuarkApiException("天翼未返回 taskId", "empty");
            for (int i = 0; i < 60; i++)
            {
                object res = await RequestAsync("open/batch/checkBatchTask", null,
                    "taskId=" + Uri.EscapeDataString(taskId) + "&type=" + type, cancel);
                long status = PanJson.AsLong(PanJson.Get(res, "taskStatus"));
                if (status == 4)
                {
                    long failed = PanJson.AsLong(PanJson.Get(res, "failedCount"));
                    if (failed > 0)
                        throw new QuarkApiException("天翼批量任务部分失败（failedCount=" + failed + "）", "taskfail");
                    long succeeded = PanJson.AsLong(PanJson.Get(res, "successedCount"));
                    if (expectedCount > 0 && succeeded > 0 && succeeded < expectedCount)
                        throw new QuarkApiException("天翼批量任务未全部成功（" + succeeded + "/" + expectedCount + "）", "taskfail");
                    return;
                }
                if (status == 2)
                    throw new QuarkApiException("天翼目标目录有同名文件", "conflict");
                if (status == -1 || status == 5)
                    throw new QuarkApiException("天翼批量任务失败（status=" + status + "）", "taskfail");
                await Task.Delay(800, cancel);
            }
            throw new QuarkApiException("天翼批量任务超时", "timeout");
        }

        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "取直链");
            var links = new List<DownloadLink>();
            foreach (var f in files)
            {
                object res = await RequestAsync("open/file/getFileDownloadUrl",
                    "fileId=" + Uri.EscapeDataString(f.Fid) + "&dt=1", null, cancel);
                string url = PanJson.AsString(PanJson.Get(res, "fileDownloadUrl")) ?? "";
                // 签名 URL 保字节：只还原 HTML 转义，不重建 query。
                url = url.Replace("&amp;", "&");
                if (url.StartsWith("http://download.cloud.189.cn", StringComparison.OrdinalIgnoreCase))
                    url = "https://" + url.Substring("http://".Length);
                if (string.IsNullOrEmpty(url))
                    throw new QuarkApiException("天翼未返回直链", "empty");
                links.Add(new DownloadLink
                {
                    Fid = f.Fid, DownloadUrl = url, Name = f.Name, Size = f.Size, Md5 = f.Md5,
                });
            }
            return links;
        }

        public async Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default)
        {
            if (storedIds == null || storedIds.Count == 0)
                return;
            var infos = new List<object>();
            foreach (string id in storedIds)
                infos.Add(new Dictionary<string, object>
                {
                    { "fileId", id }, { "fileName", "" }, { "isFolder", 1 },
                });
            object task = await RequestAsync("open/batch/createBatchTask", null,
                "type=DELETE&taskInfos=" + Uri.EscapeDataString(PanJson.Serialize(infos)), cancel);
            await WaitBatchAsync(PanJson.AsString(PanJson.Get(task, "taskId")) ?? "", "DELETE", 0, cancel);
        }

        public async Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default)
        {
            if (fileIds == null || fileIds.Count == 0)
                return;
            var infos = new List<object>();
            foreach (string id in fileIds)
                infos.Add(new Dictionary<string, object>
                {
                    { "fileId", id }, { "fileName", "" }, { "isFolder", 0 },
                });
            object task = await RequestAsync("open/batch/createBatchTask", null,
                "type=DELETE&taskInfos=" + Uri.EscapeDataString(PanJson.Serialize(infos)), cancel);
            await WaitBatchAsync(PanJson.AsString(PanJson.Get(task, "taskId")) ?? "", "DELETE", 0, cancel);
        }

        public async Task<IReadOnlyList<QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "浏览我的网盘");
            var list = new List<QuarkFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            // 界面根目录传 "0"：天翼根目录 id 是 -11，不是 0。
            string folderId = string.IsNullOrEmpty(parentId) || parentId == "0" ? RootFolder : parentId;
            for (int page = 1; page <= 200; page++)
            {
                object res = await RequestAsync("open/file/listFiles",
                    "folderId=" + Uri.EscapeDataString(folderId)
                    + "&pageNum=" + page + "&pageSize=60&iconOption=5"
                    + "&orderBy=lastOpTime&descending=true&mediaType=0", null, cancel);
                object ao = PanJson.Get(res, "fileListAO") ?? res;
                List<PanFileEntry> entries = MapEntries(
                    PanJson.Get(ao, "folderList"), PanJson.Get(ao, "fileList"));
                int added = 0;
                foreach (var e in entries)
                    if (seen.Add(e.Fid))
                    {
                        list.Add(new QuarkFileEntry
                        {
                            Fid = e.Fid, Name = e.Name, Size = e.Size, IsDir = e.IsDir, Token = e.Token,
                            ModifiedAtUtc = e.ModifiedAtUtc,
                        });
                        added++;
                    }
                long count = PanJson.AsLong(PanJson.Get(ao, "count"));
                if (added == 0 || (count > 0 && list.Count >= count) || list.Count >= 10000)
                    break;
            }
            return list;
        }

        public async Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default)
        {
            if (!IsLoggedIn)
                return new PanSpaceInfo();
            try
            {
                object res = await RequestAsync("portal/getUserSizeInfo",
                    "needClassification=true", null, cancel);
                object cap = PanJson.Get(res, "cloudCapacityInfo") ?? res;
                return new PanSpaceInfo
                {
                    Total = PanJson.AsLong(PanJson.Get(cap, "totalSize")),
                    Used = PanJson.AsLong(PanJson.Get(cap, "usedSize")),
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
                _loginState = PanLoginState.Expired("没有 COOKIE_LOGIN_USER Cookie");
                _lastError = _loginState.Reason;
                return (false, "");
            }
            try
            {
                object res = await RequestAsync("open/user/getUserInfoForPortal", null, null, cancel);
                _nick = PanJson.AsString(PanJson.Get(res, "nickName"))
                        ?? PanJson.AsString(PanJson.GetPath(res, "userExtResp", "nickName"))
                        ?? PanJson.AsString(PanJson.Get(res, "loginName")) ?? "";
                _userId = PanJson.AsString(PanJson.Get(res, "userId")) ?? "";
                _loginState = PanLoginState.Ok(_nick);
                _lastError = "";
                return (true, _nick);
            }
            catch (Exception ex)
            {
                _loginState = PanLoginClassifier.FromTianyiException(ex);
                _lastError = _loginState.Reason;
                return (false, "");
            }
        }

        public async Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default)
        {
            try
            {
                await RequestAsync("open/share/getShareInfoByCodeV2",
                    "shareCode=" + Uri.EscapeDataString(shareRef.ShareId), null, cancel);
                return new ShareProbeResult { Status = ShareProbeStatus.Alive };
            }
            catch (QuarkApiException ex)
            {
                string code = PanJson.AsString(ex.Code);
                if (IsShareInvalid(code))
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Invalid,
                        Reason = "分享已失效或取消（" + code + "）",
                    };
                if (code == "AccessCodeError" || code == "ShareAccessCodeError"
                    || code == "ShareAccessCodeNotMatch")
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "需要访问码或访问码不正确，暂时判断不了",
                    };
                if (code == "ShareAuditWaiting")
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "分享审核中，稍后再试",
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
            try { root = await ListOwnDirAsync(RootFolder, cancel).ConfigureAwait(false); }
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
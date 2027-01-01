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

namespace GeZi.Providers.Pan115
{
    /// <summary>115 网盘客户端：网页 Cookie 登录；分享走 share/snap + app/share/downurl 免转存直链；自有盘走电脑端加密 downurl。</summary>
    public sealed class Pan115Client : IPanProvider, IPanLoginStateSource, IPanShareSaver, IPanLegacyTempCleaner
    {
        /// <summary>诊断日志钩子，由主程序挂到落盘日志（Detail 级）。</summary>
        public static Action<string> Log;

        private static void Diag(string msg)
        {
            try
            {
                var h = Log;
                if (h != null) h(msg);
            }
            catch
            {
                // 日志失败勿影响取链
            }
        }

        private const string ApiBase = "https://webapi.115.com";
        private const string ShareSnapBase = "https://115cdn.com/webapi";
        private const string ProApiBase = "https://proapi.115.com";
        private const string ShareHost = "https://115cdn.com";
        private const string WebUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
            + "(KHTML, like Gecko) Chrome/127.0.0.0 Safari/537.36";
        private const string ClientUa = "Mozilla/5.0 115Browser/36.0.1";
        private const string Referer = "https://115.com/";

        private readonly HttpClient _http;
        private readonly HttpClientHandler _handler;
        private readonly string _cookie;
        private readonly bool _hasSession;
        private string _userId = "";
        private string _nick = "";
        private string _lastError = "";
        private PanLoginState _loginState = PanLoginState.Unknown("尚未校验");
        private readonly Dictionary<string, string> _shareUserIds = new Dictionary<string, string>();
        private bool _disposed;

        public Pan115Client(string cookie)
        {
            _cookie = cookie ?? "";
            _hasSession = _cookie.IndexOf("UID=", StringComparison.OrdinalIgnoreCase) >= 0;
            _userId = ExtractUid(_cookie);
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

        public PanKind Kind { get { return PanKind.Pan115; } }
        public string DisplayName { get { return "115网盘"; } }
        public PanCapabilities Capabilities { get { return PanProviderRegistry.CapabilitiesOf(PanKind.Pan115); } }
        public bool IsLoggedIn { get { return _hasSession; } }
        public string AccountName { get { return string.IsNullOrEmpty(_nick) ? _userId : _nick; } }
        public string AccountId { get { return _userId; } }
        public string AvatarUrl { get { return ""; } }
        public string LastError { get { return _lastError; } }
        public PanLoginState LoginState { get { return _loginState; } }

        private static long AsLongOr(object o, long fallback)
        {
            long v = PanJson.AsLong(o);
            return v != 0 ? v : fallback;
        }

        private static string ExtractUid(string cookie)
        {
            if (string.IsNullOrEmpty(cookie)) return "";
            foreach (var part in cookie.Split(';'))
            {
                var kv = part.Trim();
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(kv.Substring(0, eq).Trim(), "UID", StringComparison.OrdinalIgnoreCase)) continue;
                string v = kv.Substring(eq + 1).Trim();
                int cut = v.IndexOf('_');
                return cut > 0 ? v.Substring(0, cut) : v;
            }
            return "";
        }

        /// <summary>分享页 Referer：115 分享接口按分享页校验来源（与 115driver 一致）。</summary>
        private static string ShareReferer(string shareCode, string passcode)
        {
            string code = shareCode ?? "";
            if (string.IsNullOrEmpty(passcode))
                return ShareHost + "/s/" + code;
            return ShareHost + "/s/" + code + "?password=" + passcode + "&";
        }

        private HttpRequestMessage BuildRequest(HttpMethod method, string url, string body = null, string ua = null,
            string referer = null)
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.TryAddWithoutValidation("User-Agent", ua ?? WebUa);
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            req.Headers.TryAddWithoutValidation("Referer", string.IsNullOrEmpty(referer) ? Referer : referer);
            if (!string.IsNullOrEmpty(_cookie))
                req.Headers.TryAddWithoutValidation("Cookie", _cookie);
            if (body != null)
                req.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
            return req;
        }

        /// <summary>从响应头 Set-Cookie 里取 path 绑定的下载专用 Cookie（115 直链 CDN 只认这一条）。</summary>
        private static string ExtractGuestCookie(HttpResponseMessage res)
        {
            IEnumerable<string> values;
            if (!res.Headers.TryGetValues("Set-Cookie", out values)) return "";
            string fallback = null;
            foreach (var raw in values)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                int semi = raw.IndexOf(';');
                string pair = (semi >= 0 ? raw.Substring(0, semi) : raw).Trim();
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string name = pair.Substring(0, eq).Trim();
                if (name.Equals("expires", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("path", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("domain", StringComparison.OrdinalIgnoreCase)) continue;
                if (fallback == null) fallback = pair;
                int p = raw.IndexOf("path=", StringComparison.OrdinalIgnoreCase);
                if (p >= 0)
                {
                    string path = raw.Substring(p + 5);
                    int cut = path.IndexOf(';');
                    if (cut >= 0) path = path.Substring(0, cut);
                    path = path.Trim();
                    if (path.Length > 0 && path != "/") return pair;
                }
            }
            return fallback ?? "";
        }

        private async Task<object> GetJsonAsync(string url, CancellationToken cancel, string ua = null, string referer = null)
        {
            using (var req = BuildRequest(HttpMethod.Get, url, null, ua, referer))
            using (var res = await _http.SendAsync(req, cancel).ConfigureAwait(false))
            {
                string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                if ((int)res.StatusCode == 401)
                    throw new QuarkApiException("115 登录已失效，请重新网页登录", "401");
                if (!res.IsSuccessStatusCode)
                    throw new QuarkApiException("115 请求失败（HTTP " + (int)res.StatusCode + "），请稍后重试", ((int)res.StatusCode).ToString());
                object json;
                try { json = PanJson.Deserialize(text); }
                catch { throw new QuarkApiException("115 返回了验证页面，请在网页登录中完成验证后重试", "Verify"); }
                return CheckState(json);
            }
        }

        private async Task<(object json, string guestCookie)> PostFormAsync(string url, string form, CancellationToken cancel,
            string ua = null, string referer = null)
        {
            using (var req = BuildRequest(HttpMethod.Post, url, form, ua, referer))
            using (var res = await _http.SendAsync(req, cancel).ConfigureAwait(false))
            {
                // 115 proapi 取链有时先 302 到 dl.115cdn.net/files/dl302?...，GET 该地址才返回 JSON。
                if (IsRedirect(res.StatusCode))
                    return await FollowRedirectAsync(res, ua, referer, cancel).ConfigureAwait(false);
                return await ReadJsonAsync(res).ConfigureAwait(false);
            }
        }

        private static bool IsRedirect(HttpStatusCode code)
        {
            int c = (int)code;
            return c == 301 || c == 302 || c == 303 || c == 307 || c == 308;
        }

        private async Task<(object json, string guestCookie)> FollowRedirectAsync(HttpResponseMessage first,
            string ua, string referer, CancellationToken cancel)
        {
            Uri next = first.Headers.Location;
            string guest = ExtractGuestCookie(first);
            for (int hop = 0; hop < 4 && next != null; hop++)
            {
                using (var req = BuildRequest(HttpMethod.Get, next.ToString(), null, ua, referer))
                using (var res = await _http.SendAsync(req, cancel).ConfigureAwait(false))
                {
                    if (IsRedirect(res.StatusCode))
                    {
                        next = res.Headers.Location;
                        continue;
                    }
                    var r = await ReadJsonAsync(res).ConfigureAwait(false);
                    return (r.json, string.IsNullOrEmpty(r.guestCookie) ? guest : r.guestCookie);
                }
            }
            throw new QuarkApiException("115 请求被重定向但未返回结果，请稍后重试", "Redirect");
        }

        private static async Task<(object json, string guestCookie)> ReadJsonAsync(HttpResponseMessage res)
        {
            string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            if ((int)res.StatusCode == 401)
                throw new QuarkApiException("115 登录已失效，请重新网页登录", "401");
            if (!res.IsSuccessStatusCode)
                throw new QuarkApiException("115 请求失败（HTTP " + (int)res.StatusCode + "），请稍后重试", ((int)res.StatusCode).ToString());
            object json;
            try { json = PanJson.Deserialize(text); }
            catch { throw new QuarkApiException("115 返回了验证页面，请在网页登录中完成验证后重试", "Verify"); }
            if (json == null)
                throw new QuarkApiException("115 返回了验证页面，请在网页登录中完成验证后重试", "Verify");
            return (CheckState(json), ExtractGuestCookie(res));
        }

        private static object CheckState(object json)
        {
            long errno = PanJson.AsLong(PanJson.Get(json, "errno"));
            if (errno == 0) errno = PanJson.AsLong(PanJson.Get(json, "errNo"));
            if (errno == 0) errno = PanJson.AsLong(PanJson.Get(json, "code"));
            string msg = PanJson.AsString(PanJson.Get(json, "error"))
                ?? PanJson.AsString(PanJson.Get(json, "errmsg"))
                ?? PanJson.AsString(PanJson.Get(json, "message"))
                ?? PanJson.AsString(PanJson.Get(json, "msg")) ?? "";
            bool state = PanJson.AsBool(PanJson.Get(json, "state"));
            if (errno == 99 || errno == 401 || errno == 990001
                || (!state && (msg.IndexOf("未登录", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("登录", StringComparison.Ordinal) >= 0)))
                throw new QuarkApiException("115 登录已失效，请重新网页登录", "990001");
            if (!state)
            {
                if (errno == 4100001 || msg.IndexOf("同意分享协议", StringComparison.Ordinal) >= 0)
                    throw new QuarkApiException("请先在 115 官网同意分享协议，再返回创建分享", "4100001");
                if (msg.IndexOf("提取码", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("访问码", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("密码", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("口令", StringComparison.Ordinal) >= 0)
                    throw new QuarkApiException("115 提取码错误或缺失，请检查后重试（" + msg + "）", "4100008");
                if (msg.IndexOf("取消", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("过期", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("不存在", StringComparison.Ordinal) >= 0)
                    throw new QuarkApiException("115 文件或分享已失效，请刷新或重新获取分享链接", "4100002");
                if (msg.IndexOf("频繁", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("验证", StringComparison.Ordinal) >= 0
                    || msg.IndexOf("风控", StringComparison.Ordinal) >= 0)
                    throw new QuarkApiException("115 请求受限，请稍后重试或在官方网页完成验证", "Risk");
                throw new QuarkApiException("115 请求未成功（" + errno + "）：" + msg, errno.ToString());
            }
            return json;
        }

        public async Task<(bool ok, string nick)> ValidateAsync(CancellationToken cancel = default)
        {
            if (!_hasSession)
            {
                _loginState = PanLoginState.Expired("没有 UID Cookie");
                _lastError = _loginState.Reason;
                return (false, "");
            }
            try
            {
                object res = await GetJsonAsync(ApiBase + "/user/info?ct=json", cancel).ConfigureAwait(false);
                string data = PanJson.AsString(PanJson.Get(res, "data")) ?? "";
                _nick = data;
                if (string.IsNullOrEmpty(_userId)) _userId = ExtractUid(_cookie);
                _loginState = PanLoginState.Ok(string.IsNullOrEmpty(_nick) ? _userId : _nick);
                _lastError = "";
                return (true, string.IsNullOrEmpty(_nick) ? _userId : _nick);
            }
            catch (Exception ex)
            {
                _loginState = PanLoginClassifier.FromPan115Exception(ex);
                _lastError = _loginState.Reason;
                return (false, "");
            }
        }

        public async Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default)
        {
            string cid = string.IsNullOrEmpty(parentFid) ? "0" : parentFid;
            string url = ShareSnapBase + "/share/snap?share_code=" + Uri.EscapeDataString(shareRef.ShareId ?? "")
                + "&receive_code=" + Uri.EscapeDataString(shareRef.Passcode ?? "")
                + "&offset=0&limit=100&asc=0&cid=" + Uri.EscapeDataString(cid)
                + "&format=json";
            object res = await GetJsonAsync(url, cancel, null,
                ShareReferer(shareRef.ShareId, shareRef.Passcode)).ConfigureAwait(false);
            object data = PanJson.Get(res, "data");
            string uid = PanJson.AsString(PanJson.GetPath(data, "userinfo", "user_id")) ?? "";
            if (!string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(shareRef.ShareId))
                _shareUserIds[shareRef.ShareId] = uid;
            var list = new List<PanFileEntry>();
            var arr = PanJson.AsArray(PanJson.Get(data, "list"));
            if (arr != null)
            {
                foreach (var it in arr)
                {
                    PanFileEntry e = MapShareEntry(it);
                    if (string.IsNullOrEmpty(e.Fid)) continue;
                    list.Add(e);
                }
            }
            return list;
        }

        /// <summary>分享列表条目归一化：snap 的 t 是秒级修改时间（te 若存在也优先）。</summary>
        internal static PanFileEntry MapShareEntry(object it)
        {
            string fid = PanJson.AsString(PanJson.Get(it, "fid")) ?? "";
            bool isDir = AsLongOr(PanJson.Get(it, "fc"), fid.Length == 0 ? 0 : 1) == 0;
            string id = isDir ? (PanJson.AsString(PanJson.Get(it, "cid")) ?? "") : fid;
            return new PanFileEntry
            {
                Fid = id,
                Name = PanJson.AsString(PanJson.Get(it, "n")) ?? "",
                Size = isDir ? 0 : PanJson.AsLong(PanJson.Get(it, "s")),
                IsDir = isDir,
                Token = PanJson.AsString(PanJson.Get(it, "pc")) ?? "",
                ModifiedAtUtc = PanTime.FromUnix(PanJson.Get(it, "te") ?? PanJson.Get(it, "t")),
            };
        }

        public async Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            var result = new List<DownloadLink>();
            if (files == null || files.Count == 0) return result;
            string shareCode = shareRef.ShareId ?? "";
            string receiveCode = shareRef.Passcode ?? "";
            string referer = ShareReferer(shareCode, receiveCode);
            foreach (var f in files)
            {
                if (f == null || f.IsDir) continue;
                // 2026-09 起旧接口 webapi.115.com/share/downurl 对第三方客户端一律 50029「当前版本过低」；
                // 改走电脑端分享接口 proapi.115.com/app/share/downurl（m115 加密，与 115driver 一致）。
                var key = Pan115Crypto.NewKey();
                string payload = "{\"share_code\":\"" + Escape(shareCode)
                    + "\",\"receive_code\":\"" + Escape(receiveCode)
                    + "\",\"file_id\":\"" + Escape(f.Fid ?? "") + "\"}";
                string data = Pan115Crypto.Encode(payload, key);
                long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                var post = await PostFormAsync(ProApiBase + "/app/share/downurl?t=" + ts,
                    "data=" + Uri.EscapeDataString(data), cancel, ClientUa, referer).ConfigureAwait(false);
                string enc = PanJson.AsString(PanJson.Get(post.json, "data")) ?? "";
                if (string.IsNullOrEmpty(enc))
                    throw new QuarkApiException("115 未返回可用下载地址，请检查官方网页中的下载权限", "NoUrl");
                string plain = Pan115Crypto.Decode(enc, key);
                object decoded = PanJson.Deserialize(plain);
                string fileUrl = PanJson.AsString(PanJson.GetPath(decoded, "url", "url"))
                    ?? PanJson.AsString(PanJson.Get(decoded, "url")) ?? "";
                if (string.IsNullOrEmpty(fileUrl))
                    throw new QuarkApiException("115 未返回可用下载地址，请检查官方网页中的下载权限", "NoUrl");
                long size = AsLongOr(PanJson.Get(decoded, "fs"), f.Size);
                result.Add(new DownloadLink
                {
                    Fid = f.Fid,
                    Name = PanJson.AsString(PanJson.Get(decoded, "fn")) ?? f.Name,
                    Size = size > 0 ? size : f.Size,
                    Sha1 = PanJson.AsString(PanJson.Get(decoded, "sha1")),
                    DownloadUrl = fileUrl,
                    GuestCookie = post.guestCookie,
                    MaxConnections = ParseConnLimit(fileUrl),
                });
            }
            return result;
        }

        private static string Escape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// <summary>115 直链 URL 的 c 参数是同时连接数上限（0=不限），超过会 403「115 pmt 3-2」。</summary>
        private static int ParseConnLimit(string url)
        {
            if (string.IsNullOrEmpty(url)) return 0;
            int q = url.IndexOf('?');
            if (q < 0) return 0;
            string query = url.Substring(q + 1);
            int hash = query.IndexOf('#');
            if (hash >= 0) query = query.Substring(0, hash);
            foreach (var part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(part.Substring(0, eq), "c", StringComparison.Ordinal)) continue;
                int v;
                if (int.TryParse(part.Substring(eq + 1), out v) && v > 0) return v;
            }
            return 0;
        }

        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            var result = new List<DownloadLink>();
            if (files == null || files.Count == 0) return result;
            foreach (var f in files)
            {
                if (f == null || f.IsDir) continue;
                string pick = f.Token ?? "";
                if (string.IsNullOrEmpty(pick))
                    throw new QuarkApiException("115 下载标识缺失，请刷新文件列表", "NoPick");
                var key = Pan115Crypto.NewKey();
                string payload = "{\"pickcode\":\"" + Escape(pick) + "\"}";
                string data = Pan115Crypto.Encode(payload, key);
                long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                var post = await PostFormAsync(ProApiBase + "/app/chrome/downurl?t=" + ts,
                    "data=" + Uri.EscapeDataString(data), cancel, ClientUa).ConfigureAwait(false);
                string enc = PanJson.AsString(PanJson.Get(post.json, "data")) ?? "";
                if (string.IsNullOrEmpty(enc))
                    throw new QuarkApiException("115 未返回下载信息", "NoData");
                string plain = Pan115Crypto.Decode(enc, key);
                object decoded = PanJson.Deserialize(plain);
                // 响应形如 { "<fid>": { file_name, file_size, url: { url } } }；按 115driver 取第一个带 url 的项。
                object info = null;
                var dict = PanJson.AsDict(decoded);
                if (dict != null)
                {
                    foreach (var kv in dict)
                    {
                        if (kv.Value != null && PanJson.Get(kv.Value, "url") != null)
                        {
                            info = kv.Value;
                            break;
                        }
                    }
                }
                if (info == null) info = decoded;
                string url = PanJson.AsString(PanJson.GetPath(info, "url", "url"));
                if (string.IsNullOrEmpty(url))
                {
                    object u = PanJson.Get(info, "url");
                    url = u is string ? (string)u : (PanJson.AsString(PanJson.Get(u, "url")) ?? "");
                }
                if (string.IsNullOrEmpty(url))
                    throw new QuarkApiException("115 未返回可用下载地址，请检查官方网页中的下载权限", "NoUrl");
                long size = AsLongOr(PanJson.Get(info, "file_size"), f.Size);
                result.Add(new DownloadLink
                {
                    Fid = f.Fid,
                    Name = PanJson.AsString(PanJson.Get(info, "file_name")) ?? f.Name,
                    Size = size > 0 ? size : f.Size,
                    Sha1 = PanJson.AsString(PanJson.Get(info, "sha1")),
                    DownloadUrl = url,
                    GuestCookie = post.guestCookie,
                    MaxConnections = ParseConnLimit(url),
                });
            }
            return result;
        }

        public async Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default)
        {
            if (storedIds == null || storedIds.Count == 0) return;
            await DeleteFilesAsync(storedIds, cancel).ConfigureAwait(false);
        }

        private async Task<string> CreateFolderAsync(string pid, string name, CancellationToken cancel)
        {
            string form = "pid=" + Uri.EscapeDataString(string.IsNullOrEmpty(pid) ? "0" : pid)
                + "&cname=" + Uri.EscapeDataString(name ?? "");
            var post = await PostFormAsync(ApiBase + "/files/add", form, cancel).ConfigureAwait(false);
            string cid = PanJson.AsString(PanJson.Get(post.json, "cid"))
                ?? PanJson.AsString(PanJson.GetPath(post.json, "data", "cid")) ?? "";
            if (string.IsNullOrEmpty(cid))
                throw new QuarkApiException("115 创建临时文件夹失败", "empty");
            return cid;
        }

        /// <summary>根目录 GeZi 中转文件夹：已有就复用，没有就建（与阿里/139/天翼/PikPak 一致）。</summary>
        private async Task<string> EnsureRootFolderAsync(CancellationToken cancel)
        {
            try
            {
                var root = await ListOwnDirAsync("0", cancel).ConfigureAwait(false);
                foreach (var e in root)
                {
                    if (e.IsDir && string.Equals(e.Name, "GeZi", StringComparison.Ordinal))
                        return e.Fid;
                }
            }
            catch
            {
                // 列根目录失败不阻断转存：下面仍会尝试建 GeZi。
            }
            return await CreateFolderAsync("0", "GeZi", cancel).ConfigureAwait(false);
        }

        /// <summary>清理旧版留在根目录的 GeZi临时转存_* 文件夹（只处理本程序生成的旧命名，不碰用户目录）。</summary>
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
            await DeleteFilesAsync(ids, cancel).ConfigureAwait(false);
            return ids.Count;
        }

        /// <summary>转存分享到自己的临时文件夹再取链（默认路线；容量不足由上层降级免转存直链）。</summary>
        public async Task<IReadOnlyList<DownloadLink>> SaveShareAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            var result = new List<DownloadLink>();
            if (files == null || files.Count == 0) return result;
            string shareCode = shareRef.ShareId ?? "";
            string receiveCode = shareRef.Passcode ?? "";
            var ids = new List<string>();
            foreach (var f in files)
                if (f != null && !f.IsDir && !string.IsNullOrEmpty(f.Fid)) ids.Add(f.Fid);
            if (ids.Count == 0) return result;

            // 2026-12-26：转存目录统一 GeZi（用户要求）——根目录 GeZi 下建 t_<12位> 随机子目录（与阿里/139/天翼/PikPak 一致）。
            string rootId = await EnsureRootFolderAsync(cancel).ConfigureAwait(false);
            if (string.IsNullOrEmpty(rootId))
                throw new QuarkApiException("115 无法创建 GeZi 中转文件夹", "empty");
            string tempName = "t_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string tempId = await CreateFolderAsync(rootId, tempName, cancel).ConfigureAwait(false);
            try
            {
                string form = "share_code=" + Uri.EscapeDataString(shareCode)
                    + "&receive_code=" + Uri.EscapeDataString(receiveCode)
                    + "&file_id=" + Uri.EscapeDataString(string.Join(",", ids))
                    + "&cid=" + Uri.EscapeDataString(tempId);
                await PostFormAsync(ApiBase + "/share/receive", form, cancel).ConfigureAwait(false);

                // 转存不返回新文件 id：列临时目录按名字匹配（重试等落盘）。
                var saved = new Dictionary<string, QuarkFileEntry>(StringComparer.Ordinal);
                for (int round = 0; round < 10; round++)
                {
                    if (round > 0) await Task.Delay(500, cancel).ConfigureAwait(false);
                    var entries = await ListOwnDirAsync(tempId, cancel).ConfigureAwait(false);
                    foreach (var e in entries)
                    {
                        if (e.IsDir) continue;
                        string nm = e.Name ?? "";
                        if (!saved.ContainsKey(nm)) saved[nm] = e;
                    }
                    bool all = true;
                    foreach (var f in files)
                    {
                        if (f == null || f.IsDir) continue;
                        if (!saved.ContainsKey(f.Name ?? "")) { all = false; break; }
                    }
                    if (all) break;
                }

                var targets = new List<PanFileEntry>();
                var bySavedFid = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var f in files)
                {
                    if (f == null || f.IsDir) continue;
                    QuarkFileEntry e;
                    if (!saved.TryGetValue(f.Name ?? "", out e))
                        throw new QuarkApiException("115 转存未确认文件「" + f.Name + "」", "partial");
                    targets.Add(new PanFileEntry
                    {
                        Fid = e.Fid,
                        Token = e.Token,
                        Name = e.Name,
                        Size = e.Size > 0 ? e.Size : f.Size,
                    });
                    bySavedFid[e.Fid] = f.Fid;
                }
                var links = await GetOwnDownloadLinksAsync(targets, cancel).ConfigureAwait(false);
                foreach (var l in links)
                {
                    string origFid;
                    if (bySavedFid.TryGetValue(l.Fid ?? "", out origFid))
                    {
                        l.StoredFileId = l.Fid;
                        l.Fid = origFid;
                    }
                    l.StoredId = tempId;
                    result.Add(l);
                }
                return result;
            }
            catch
            {
                try { await DeleteFilesAsync(new List<string> { tempId }, CancellationToken.None).ConfigureAwait(false); }
                catch { /* 转存失败时清理临时目录；清理失败不盖住原始错误。 */ }
                throw;
            }
        }

        public async Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default)
        {
            if (fileIds == null || fileIds.Count == 0) return;
            var sb = new StringBuilder();
            sb.Append("pid=0&ignore_warn=1");
            for (int i = 0; i < fileIds.Count; i++)
                sb.Append("&fid[").Append(i).Append("]=").Append(Uri.EscapeDataString(fileIds[i] ?? ""));
            string form = sb.ToString();
            try
            {
                await PostFormAsync(ApiBase + "/rb/delete", form, cancel).ConfigureAwait(false);
            }
            catch (QuarkApiException ex) when (string.Equals(ex.Code as string, "800007", StringComparison.Ordinal))
            {
                // 115 删除文件夹可能返回 800007（需确认），按参考项目再确认一次。
                await PostFormAsync(ApiBase + "/rb/delete", form, cancel).ConfigureAwait(false);
            }
        }

        public async Task<IReadOnlyList<QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default)
        {
            string cid = string.IsNullOrEmpty(parentId) ? "0" : parentId;
            var list = new List<QuarkFileEntry>();
            int offset = 0;
            for (int page = 0; page < 50; page++)
            {
                string url = ApiBase + "/files?aid=1&cid=" + Uri.EscapeDataString(cid)
                    + "&o=user_ptime&asc=0&offset=" + offset + "&show_dir=1&limit=100"
                    + "&snap=0&natsort=1&record_open_time=1&count_folders=1&format=json";
                object res = await GetJsonAsync(url, cancel).ConfigureAwait(false);
                var arr = PanJson.AsArray(PanJson.Get(res, "data"));
                if (arr == null || arr.Length == 0) break;
                foreach (var it in arr)
                {
                    QuarkFileEntry e = MapOwnEntry(it);
                    if (string.IsNullOrEmpty(e.Fid)) continue;
                    list.Add(e);
                }
                long count = PanJson.AsLong(PanJson.Get(res, "count"));
                offset += arr.Length;
                if (arr.Length < 100 || (count > 0 && offset >= count)) break;
            }
            return list;
        }

        /// <summary>自有网盘条目归一化：te/tu/upt 为修改时间；t 是创建时间，不作回退。</summary>
        internal static QuarkFileEntry MapOwnEntry(object it)
        {
            string fid = PanJson.AsString(PanJson.Get(it, "fid")) ?? "";
            bool isDir = string.IsNullOrEmpty(fid);
            string id = isDir ? (PanJson.AsString(PanJson.Get(it, "cid")) ?? "") : fid;
            return new QuarkFileEntry
            {
                Fid = id,
                Name = PanJson.AsString(PanJson.Get(it, "n")) ?? "",
                Size = isDir ? 0 : PanJson.AsLong(PanJson.Get(it, "s")),
                IsDir = isDir,
                Token = PanJson.AsString(PanJson.Get(it, "pc")) ?? "",
                ModifiedAtUtc = PanTime.FromUnix(
                    PanJson.Get(it, "te") ?? PanJson.Get(it, "tu") ?? PanJson.Get(it, "upt")),
            };
        }

        public async Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default)
        {
            object res = await GetJsonAsync(ApiBase + "/files/index_info?count_space_nums=1", cancel).ConfigureAwait(false);
            object space = PanJson.GetPath(res, "data", "space_info");
            return new PanSpaceInfo
            {
                Total = PanJson.AsLong(PanJson.GetPath(space, "all_total", "size")),
                Used = PanJson.AsLong(PanJson.GetPath(space, "all_use", "size")),
            };
        }

        public async Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default)
        {
            try
            {
                string url = ShareSnapBase + "/share/snap?share_code=" + Uri.EscapeDataString(shareRef.ShareId ?? "")
                    + "&receive_code=" + Uri.EscapeDataString(shareRef.Passcode ?? "")
                    + "&offset=0&limit=1&asc=0&cid=0&format=json";
                await GetJsonAsync(url, cancel, null,
                    ShareReferer(shareRef.ShareId, shareRef.Passcode)).ConfigureAwait(false);
                return new ShareProbeResult { Status = ShareProbeStatus.Alive };
            }
            catch (QuarkApiException ex)
            {
                string code = ex.Code == null ? "" : ex.Code.ToString();
                if (code == "4100008" || code == "4100002" || code == "4100012")
                    return new ShareProbeResult { Status = ShareProbeStatus.Invalid, Reason = ex.Message };
                return new ShareProbeResult { Status = ShareProbeStatus.Unknown, Reason = ex.Message };
            }
            catch (Exception ex)
            {
                return new ShareProbeResult { Status = ShareProbeStatus.Unknown, Reason = ex.Message };
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _http.Dispose(); } catch { }
            try { _handler.Dispose(); } catch { }
        }
    }
}

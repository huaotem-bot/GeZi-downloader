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

namespace GeZi.Providers.PikPak
{
    /// <summary>PikPak 客户端（Bearer + 设备指纹 + captcha_sign）。</summary>
    public sealed class PikPakClient : IPanProvider, IPanLoginStateSource, IPanShareSaver, IPanLegacyTempCleaner
    {
        private const string ApiBase = "https://api-drive.mypikpak.com";
        private const string UserBase = "https://user.mypikpak.com";
        private const string ClientId = "YNxT9w7GMdWvEOKa";
        private const string ClientSecret = "dbw2OtmVEeuUvIptb1Coyg";
        private const string Ua = "ANDROID-com.pikcloud.pikpak/1.21.0";
        private const string ClientVersion = "1.21.0";
        private const string PackageName = "com.pikcloud.pikpak";

        // 2026-12-26：网页版（mypikpak.com）登录拿到的 refresh_token 属于网页 client_id，
        // 用 Android 客户端 client_id 去刷新必败（invalid_grant）。网页令牌必须用网页 client_id + 网页头刷新。
        private const string WebClientId = "YUMx5nI8ZU8Ap8pm";
        private const string WebVersion = "2.0.0";
        private const string WebTimestamp = "1792067577543";
        private const string WebPackage = "mypikpak.com";
        private const string WebUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
            + "(KHTML, like Gecko) Chrome/127.0.0.0 Safari/537.36";
        private static readonly string[] WebSalts =
        {
            "C9qPpZLN8ucRTaTiUMWYS9cQvWOE",
            "+r6CQVxjzJV6LCV",
            "F",
            "pFJRC",
            "9WXYIDGrwTCz2OiVlgZa90qpECPD6olt",
            "/750aCr4lm/Sly/c",
            "RB+DT/gZCrbV",
            "",
            "CyLsf7hdkIRxRm215hl",
            "7xHvLi2tOYP0Y92b",
            "ZGTXXxu8E/MIWaEDB+Sm/",
            "1UI3",
            "E7fP5Pfijd+7K+t6Tg/NhuLq0eEUVChpJSkrKxpO",
            "ihtqpG6FMt65+Xk+tWUH2",
            "NhXXU9rg4XXdzo7u5o",
        };

        // captcha_sign 的 9 轮 salt（索引 0 为空串），顺序不可改。
        private static readonly string[] SignSalts =
        {
            "",
            "E32cSkYXC2bciKJGxRsE8ZgwmH/YwkvpD6/O9guSOa2irCwciH4xPHaH",
            "QtqgfMgHP2TFl",
            "zOKgHT56L7nIzFzDpUGhpWFrgP53m3G6ML",
            "S",
            "THxpsktzfFXizUv7DK1y/N7NZ1WhayViluBEvAJJ8bA1Wr6",
            "y9PXH3xGUhG/zQI8CaapRw2LhldCaFM9CRlKpZXJvj+pifu",
            "+RaaG7T8FRTI4cP019N5y9ofLyHE9ySFUr",
            "6Pf1l8UTeuzYldGtb/d",
        };

        /// <summary>2026-12-26：PikPak 请求网络异常（超时/连接失败）时回调，宿主据此探测并提示「代理规则把 mypikpak 走了直连」。</summary>
        public static Action<string> NetworkFailed;

        /// <summary>2026-12-26：PikPak 令牌诊断日志（刷新响应是否返回新 refresh_token、指纹、耗时、错误码），宿主挂到 LogDetail。</summary>
        public static Action<string> Diag;

        private static void NotifyDiag(string msg)
        {
            try
            {
                var cb = Diag;
                if (cb != null)
                    cb(msg);
            }
            catch
            {
                // 诊断回调失败不影响请求本身
            }
        }

        /// <summary>令牌指纹：SHA256 前 6 字节 hex + 长度（不泄露令牌原文，便于比对轮换前后是否同一令牌）。</summary>
        public static string Fingerprint(string token)
        {
            if (string.IsNullOrEmpty(token))
                return "<空>";
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(token));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 6; i++)
                    sb.Append(h[i].ToString("x2"));
                return sb.ToString() + "(" + token.Length + ")";
            }
        }

        private static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id))
                return "<空>";
            return id.Substring(0, Math.Min(8, id.Length)) + "…(" + id.Length + ")";
        }

        private static DateTime _lastNetworkFailedNotifyUtc = DateTime.MinValue;

        private static void NotifyNetworkFailed(Exception ex)
        {
            try
            {
                var cb = NetworkFailed;
                if (cb == null)
                    return;
                DateTime now = DateTime.UtcNow;
                if (now - _lastNetworkFailedNotifyUtc < TimeSpan.FromSeconds(60))
                    return;
                _lastNetworkFailedNotifyUtc = now;
                cb(ex == null ? "" : ex.Message);
            }
            catch
            {
                // 诊断回调失败不影响请求本身
            }
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
        {
            try
            {
                return await _http.SendAsync(req, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                NotifyNetworkFailed(ex);
                throw;
            }
        }

        private static async Task<HttpResponseMessage> SendStaticAsync(HttpClient http, HttpRequestMessage req, CancellationToken cancel)
        {
            try
            {
                return await http.SendAsync(req, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                NotifyNetworkFailed(ex);
                throw;
            }
        }

        private readonly HttpClient _http;
        private readonly HttpClientHandler _handler;
        private string _refreshToken;
        private readonly string _deviceId;
        private string _accessToken = "";
        private DateTime _accessExpiresAt = DateTime.MinValue;
        private string _captchaToken = "";
        private string _userId = "";
        private string _nick = "";
        private string _lastError = "";
        private PanLoginState _loginState = PanLoginState.Unknown("尚未校验");
        private readonly SemaphoreSlim _refreshGate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, string> _shareTokens =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _disposed;
        private readonly bool _webClient;
        private string _sub = "";

        public PikPakClient(string refreshToken, string deviceId)
        {
            string raw = refreshToken ?? "";
            // 2026-12-26：网页登录令牌打包串 ppw:<refresh_token>|<device_id>|<sub>|<captcha_token>（4 段）。
            // 兼容旧 3 段：第 3 段以 ck0. 开头当 captcha_token，否则当 sub。
            if (raw.StartsWith("ppw:", StringComparison.Ordinal))
            {
                _webClient = true;
                string[] parts = raw.Substring(4).Split('|');
                _refreshToken = parts.Length > 0 ? parts[0] : "";
                string webDev = parts.Length > 1 ? parts[1] : "";
                string p2 = parts.Length > 2 ? parts[2] : "";
                string p3 = parts.Length > 3 ? parts[3] : "";
                _deviceId = !string.IsNullOrEmpty(webDev)
                    ? webDev
                    : (string.IsNullOrEmpty(deviceId) ? Guid.NewGuid().ToString("N") : deviceId);
                if (!string.IsNullOrEmpty(p3))
                {
                    _sub = p2;
                    _captchaToken = p3;
                }
                else if (p2.StartsWith("ck0.", StringComparison.Ordinal))
                {
                    _captchaToken = p2;
                }
                else
                {
                    _sub = p2;
                }
            }
            else
            {
                _refreshToken = raw.StartsWith("pprt:", StringComparison.Ordinal)
                    ? raw.Substring(5)
                    : raw;
                _deviceId = string.IsNullOrEmpty(deviceId)
                    ? Guid.NewGuid().ToString("N")
                    : deviceId;
            }
            _handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                MaxConnectionsPerServer = 16,
            };
            NetworkOptions.ApplyTo(_handler);
            _http = new HttpClient(_handler) { Timeout = TimeSpan.FromSeconds(60) };
            NotifyDiag("初始化：类型=" + (_webClient ? "ppw(网页)" : "pprt/裸")
                + " rt=" + Fingerprint(_refreshToken)
                + " dev=" + ShortId(_deviceId)
                + " sub=" + (_sub ?? "")
                + " capLen=" + (_captchaToken ?? "").Length);
        }

        public PanKind Kind { get { return PanKind.PikPak; } }
        public string DisplayName { get { return "PikPak"; } }
        public PanCapabilities Capabilities { get { return PanProviderRegistry.CapabilitiesOf(PanKind.PikPak); } }
        public bool IsLoggedIn { get { return !string.IsNullOrEmpty(_refreshToken); } }
        public string AccountName { get { return _nick; } }
        public string AccountId { get { return _userId; } }
        public string AvatarUrl { get { return ""; } }
        public string LastError { get { return _lastError; } }
        public PanLoginState LoginState { get { return _loginState; } }

        /// <summary>设备指纹（登录时生成后应永久保存进配置）。</summary>
        public string DeviceId { get { return _deviceId; } }

        /// <summary>运行中的 refresh_token（续期可能轮换；调用方负责落盘）。网页令牌保留 ppw: 打包串，避免写回后丢 client_id/设备。</summary>
        public string CurrentRefreshToken
        {
            get
            {
                return _webClient
                    ? "ppw:" + _refreshToken + "|" + _deviceId + "|"
                        + (!string.IsNullOrEmpty(_sub) ? _sub : _userId) + "|" + _captchaToken
                    : _refreshToken;
            }
        }

        /// <summary>captcha_sign = "1." + 九轮 md5(client_id+version+package+device+ts + salt[i])。</summary>
        public static string CaptchaSign(string deviceId, string timestampMs)
        {
            string s = ClientId + ClientVersion + PackageName + deviceId + timestampMs;
            foreach (string salt in SignSalts)
                s = Md5Hex(s + salt);
            return "1." + s;
        }

        /// <summary>网页版 captcha_sign（网页 client_id + 网页盐 + 固定时间戳）。</summary>
        private static string WebCaptchaSign(string deviceId)
        {
            string s = WebClientId + WebVersion + WebPackage + deviceId + WebTimestamp;
            foreach (string salt in WebSalts)
                s = Md5Hex(s + salt);
            return "1." + s;
        }

        private static string Md5Hex(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private async Task RefreshAsync(CancellationToken cancel)
        {
            await _refreshGate.WaitAsync(cancel);
            try
            {
                if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessExpiresAt)
                    return;
                if (string.IsNullOrEmpty(_refreshToken))
                    throw new QuarkApiException("PikPak 未登录", "401");
                string oldRt = _refreshToken;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var req = new HttpRequestMessage(HttpMethod.Post, UserBase + "/v1/auth/token");
                var tokenBody = new Dictionary<string, object>
                {
                    { "client_id", _webClient ? WebClientId : ClientId },
                    { "grant_type", "refresh_token" }, { "refresh_token", _refreshToken },
                };
                // 网页 client 不带 client_secret（参考项目 wenxi 的 _renew）。
                if (!_webClient)
                    tokenBody["client_secret"] = ClientSecret;
                req.Content = new StringContent(PanJson.Serialize(tokenBody), Encoding.UTF8, "application/json");
                AddBaseHeaders(req);
                HttpResponseMessage resp = await SendAsync(req, cancel);
                string text = await resp.Content.ReadAsStringAsync();
                object obj = PanJson.Deserialize(text);
                string at = PanJson.AsString(PanJson.Get(obj, "access_token"));
                if (!resp.IsSuccessStatusCode || string.IsNullOrEmpty(at))
                {
                    string errCode = PanJson.AsString(PanJson.Get(obj, "error")) ?? "";
                    string errDesc = PanJson.AsString(PanJson.Get(obj, "error_description")) ?? "";
                    NotifyDiag("刷新失败：HTTP=" + (int)resp.StatusCode
                        + " 耗时=" + sw.ElapsedMilliseconds + "ms"
                        + " rt=" + Fingerprint(oldRt)
                        + " client=" + (_webClient ? "web" : "android")
                        + " error=" + errCode + " desc=" + errDesc);
                    throw new QuarkApiException(
                        errDesc != "" ? errDesc : "PikPak 续期失败",
                        errCode != "" ? errCode : "401", null, (int)resp.StatusCode);
                }
                _accessToken = at;
                // 续期响应可能轮换 refresh_token：跟上，否则下次续期用旧串必败。
                string rotated = PanJson.AsString(PanJson.Get(obj, "refresh_token"));
                if (!string.IsNullOrEmpty(rotated))
                    _refreshToken = rotated;
                long exp = PanJson.AsLong(PanJson.Get(obj, "expires_in"));
                if (exp <= 0) exp = 3600;
                _accessExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(60, exp - 60));
                _userId = PanJson.AsString(PanJson.Get(obj, "sub"))
                          ?? PanJson.AsString(PanJson.Get(obj, "user_id")) ?? _userId;
                var respDict = PanJson.AsDict(obj);
                string respKeys = respDict != null ? string.Join(",", respDict.Keys) : "?";
                string rotatedState = string.IsNullOrEmpty(rotated) ? "无"
                    : (string.Equals(rotated, oldRt, StringComparison.Ordinal) ? "相同" : "新");
                NotifyDiag("刷新成功：HTTP=" + (int)resp.StatusCode
                    + " 耗时=" + sw.ElapsedMilliseconds + "ms"
                    + " 旧rt=" + Fingerprint(oldRt)
                    + " 响应refresh_token=" + rotatedState
                    + " 新rt=" + Fingerprint(_refreshToken)
                    + " expires_in=" + exp
                    + " sub=" + _userId
                    + " 响应字段=" + respKeys);
            }
            finally
            {
                _refreshGate.Release();
            }
        }

        private void AddBaseHeaders(HttpRequestMessage req)
        {
            req.Headers.TryAddWithoutValidation("User-Agent", _webClient ? WebUa : Ua);
            req.Headers.TryAddWithoutValidation("X-Device-Id", _deviceId);
            req.Headers.TryAddWithoutValidation("X-Client-Id", _webClient ? WebClientId : ClientId);
            if (_webClient)
            {
                req.Headers.TryAddWithoutValidation("Origin", "https://mypikpak.com");
                req.Headers.TryAddWithoutValidation("Referer", "https://mypikpak.com/");
                req.Headers.TryAddWithoutValidation("X-Sdk-Version", "8.1.4");
                req.Headers.TryAddWithoutValidation("X-Protocol-Version", "301");
            }
        }

        private async Task EnsureCaptchaAsync(string action, CancellationToken cancel)
        {
            if (!string.IsNullOrEmpty(_captchaToken))
                return;
            string ts = _webClient ? WebTimestamp : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            var body = new Dictionary<string, object>
            {
                { "client_id", _webClient ? WebClientId : ClientId },
                { "device_id", _deviceId },
                { "action", action },
                { "captcha_token", "" },
                { "meta", new Dictionary<string, object>
                    {
                        { "captcha_sign", _webClient ? WebCaptchaSign(_deviceId) : CaptchaSign(_deviceId, ts) },
                        { "user_id", _userId },
                        { "package_name", _webClient ? WebPackage : PackageName },
                        { "client_version", _webClient ? WebVersion : ClientVersion },
                        { "timestamp", ts },
                    } },
                // 官方就是缺 h 的 "ttps"，照抄；网页版 redirect_uri 不同。
                { "redirect_uri", _webClient ? "https://mypikpak.com/loading" : "ttps://api.mypikpak.com/v1/auth/callback" },
            };
            var req = new HttpRequestMessage(HttpMethod.Post, UserBase + "/v1/shield/captcha/init");
            req.Content = new StringContent(PanJson.Serialize(body), Encoding.UTF8, "application/json");
            AddBaseHeaders(req);
            if (!string.IsNullOrEmpty(_accessToken))
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
            HttpResponseMessage resp = await SendAsync(req, cancel);
            object obj = PanJson.Deserialize(await resp.Content.ReadAsStringAsync());
            string url = PanJson.AsString(PanJson.Get(obj, "url"));
            if (!string.IsNullOrEmpty(url))
                throw new QuarkApiException("PikPak 要求人机验证，请在网页登录后重试", "captcha_required");
            _captchaToken = PanJson.AsString(PanJson.Get(obj, "captcha_token")) ?? "";
        }

        private async Task<object> RequestAsync(HttpMethod method, string url, object body,
            string captchaAction, CancellationToken cancel, bool allowRetry = true)
        {
            await RefreshAsync(cancel);
            await EnsureCaptchaAsync(captchaAction, cancel);
            var req = new HttpRequestMessage(method, url);
            if (body != null)
                req.Content = new StringContent(PanJson.Serialize(body), Encoding.UTF8, "application/json");
            AddBaseHeaders(req);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
            req.Headers.TryAddWithoutValidation("X-Captcha-Token", _captchaToken);
            HttpResponseMessage resp = await SendAsync(req, cancel);
            string text = await resp.Content.ReadAsStringAsync();
            object obj = PanJson.Deserialize(text);
            int status = (int)resp.StatusCode;
            string err = PanJson.AsString(PanJson.Get(obj, "error")) ?? "";
            long errCode = PanJson.AsLong(PanJson.Get(obj, "error_code"));
            if (status == 401 || errCode == 4126
                || err == "unauthenticated" || err == "invalid_grant")
            {
                if (allowRetry)
                {
                    NotifyDiag("请求返回 HTTP=" + status + " error=" + err + "，清 access_token 重试一次：" + url);
                    _accessToken = "";
                    _accessExpiresAt = DateTime.MinValue;
                    return await RequestAsync(method, url, body, captchaAction, cancel, false);
                }
                NotifyDiag("请求仍失败：HTTP=" + status + " error=" + err
                    + " desc=" + (PanJson.AsString(PanJson.Get(obj, "error_description")) ?? "")
                    + " rt=" + Fingerprint(_refreshToken) + " url=" + url);
                throw new QuarkApiException("PikPak 登录态失效", "401", null, status);
            }
            if (err == "captcha_required" || err == "captcha_invalid" || err == "captcha_token_invalid")
            {
                if (allowRetry)
                {
                    _captchaToken = "";
                    return await RequestAsync(method, url, body, captchaAction, cancel, false);
                }
                throw new QuarkApiException("PikPak 验证码校验失败", "captcha_invalid", null, status);
            }
            if (!resp.IsSuccessStatusCode)
                throw new QuarkApiException(
                    PanJson.AsString(PanJson.Get(obj, "error_description")) ?? ("HTTP " + status),
                    err, null, status);
            return obj;
        }

        /// <summary>盘 API 的 captcha action 用归一化路径（files/{id} → /drive/v1/files）。</summary>
        private static string PathAction(string path)
        {
            int q = path.IndexOf('?');
            string p = q >= 0 ? path.Substring(0, q) : path;
            if (p.StartsWith("/drive/v1/files/", StringComparison.Ordinal))
                p = "/drive/v1/files";
            return "GET:" + p;
        }

        // ---------------- IPanProvider ----------------

        public async Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default)
        {
            bool rootLike = string.IsNullOrEmpty(parentFid) || parentFid == "0";
            string token;
            if (!_shareTokens.TryGetValue(shareRef.ShareId, out token))
            {
                string url = ApiBase + "/drive/v1/share?share_id=" + Uri.EscapeDataString(shareRef.ShareId)
                    + "&limit=100&thumbnail_size=SIZE_SMALL";
                if (shareRef.HasPasscode)
                    url += "&pass_code=" + Uri.EscapeDataString(shareRef.Passcode);
                // 游客可访问：仅设备头，无 Bearer。
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                AddBaseHeaders(req);
                HttpResponseMessage resp = await SendAsync(req, cancel);
                object obj = PanJson.Deserialize(await resp.Content.ReadAsStringAsync());
                token = PanJson.AsString(PanJson.Get(obj, "pass_code_token")) ?? "";
                if (string.IsNullOrEmpty(token))
                    throw new QuarkApiException("PikPak 分享打不开（pass_code_token 为空）", "share");
                _shareTokens[shareRef.ShareId] = token;
                if (rootLike)
                    return MapShareFiles(PanJson.Get(obj, "files"), "");
            }
            string parentId = rootLike
                ? ""
                : LastSegment(parentFid);
            string detail = ApiBase + "/drive/v1/share/detail?share_id=" + Uri.EscapeDataString(shareRef.ShareId)
                + "&pass_code_token=" + Uri.EscapeDataString(token)
                + "&limit=100&thumbnail_size=SIZE_SMALL";
            if (!string.IsNullOrEmpty(parentId))
                detail += "&parent_id=" + Uri.EscapeDataString(parentId);
            object res = await RequestAsync(HttpMethod.Get, detail, null,
                "GET:/drive/v1/share/detail", cancel);
            return MapShareFiles(PanJson.Get(res, "files"), parentFid);
        }

        private static string LastSegment(string path)
        {
            int i = path.LastIndexOf('/');
            return i >= 0 ? path.Substring(i + 1) : path;
        }

        internal static List<PanFileEntry> MapShareFiles(object files, string parentPath)
        {
            var list = new List<PanFileEntry>();
            foreach (object o in PanJson.AsArray(files) ?? new object[0])
            {
                string id = PanJson.AsString(PanJson.Get(o, "id")) ?? "";
                bool dir = PanJson.AsString(PanJson.Get(o, "kind")) == "drive#folder";
                // 嵌套目录 id 存为「祖先/…/自身」，restore 时拆 ancestor_ids。
                string full = string.IsNullOrEmpty(parentPath) ? id : parentPath + "/" + id;
                list.Add(new PanFileEntry
                {
                    Fid = full,
                    Name = PanJson.AsString(PanJson.Get(o, "name")) ?? "",
                    Size = PanJson.AsLong(PanJson.Get(o, "size")),
                    IsDir = dir,
                    Token = full,
                    ModifiedAtUtc = PanTime.FromIso(PanJson.Get(o, "modified_time")),
                });
            }
            return list;
        }

        private async Task<(string id, string name)> CreateTempFolderAsync(CancellationToken cancel)
        {
            string rootId = "";
            try
            {
                IReadOnlyList<QuarkFileEntry> root = await ListOwnDirAsync("", cancel).ConfigureAwait(false);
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
                rootId = await CreateFolderAsync("", "GeZi", cancel).ConfigureAwait(false);

            string name = "t_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string id = await CreateFolderAsync(rootId, name, cancel).ConfigureAwait(false);
            return (id, name);
        }

        private async Task<string> CreateFolderAsync(string parentId, string name, CancellationToken cancel)
        {
            object mk = await RequestAsync(HttpMethod.Post, ApiBase + "/drive/v1/files",
                new Dictionary<string, object>
                {
                    { "kind", "drive#folder" },
                    { "name", name },
                    { "parent_id", parentId ?? "" },
                }, "POST:/drive/v1/files", cancel);
            string id = PanJson.AsString(PanJson.GetPath(mk, "file", "id"))
                     ?? PanJson.AsString(PanJson.Get(mk, "id")) ?? "";
            if (string.IsNullOrEmpty(id))
                throw new QuarkApiException("PikPak 临时目录创建失败", "empty");
            return id;
        }

        /// <summary>默认转存路线：PikPak 分享先 restore 到 GeZi 下的临时子目录再取链。</summary>
        public Task<IReadOnlyList<DownloadLink>> SaveShareAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            return GetShareDownloadLinksAsync(shareRef, files, cancel);
        }

        public async Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "分享取直链（需转存）");
            string token;
            if (!_shareTokens.TryGetValue(shareRef.ShareId, out token))
                throw new QuarkApiException("请先解析分享再取链", "share");

            string tempId = "";
            try
            {
                var temp = await CreateTempFolderAsync(cancel).ConfigureAwait(false);
                tempId = temp.id;

                var ids = new List<string>();
                var ancestors = new List<string>();
                var seenAnc = new HashSet<string>(StringComparer.Ordinal);
                foreach (var f in files)
                {
                    string[] segs = (f.Fid ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (segs.Length == 0)
                        continue;
                    ids.Add(segs[segs.Length - 1]);
                    // ancestor_ids 要的是每一级祖先 id，不是拼起来的整条路径。
                    for (int i = 0; i < segs.Length - 1; i++)
                        if (seenAnc.Add(segs[i]))
                            ancestors.Add(segs[i]);
                }
                if (ids.Count == 0)
                    throw new QuarkApiException("PikPak 未选中可转存的文件", "empty");
                object restore = await RequestAsync(HttpMethod.Post, ApiBase + "/drive/v1/share/restore",
                    new Dictionary<string, object>
                    {
                        { "share_id", shareRef.ShareId },
                        { "pass_code_token", token },
                        { "file_ids", ids },
                        { "ancestor_ids", ancestors },
                        { "parent_id", tempId },
                        { "specify_parent_id", true },
                    }, "POST:/drive/v1/share/restore", cancel);
                string taskId = PanJson.AsString(PanJson.Get(restore, "restore_task_id")) ?? "";
                bool done = false;
                for (int i = 0; i < 60; i++)
                {
                    object t = await RequestAsync(HttpMethod.Get,
                        ApiBase + "/drive/v1/tasks/" + Uri.EscapeDataString(taskId), null,
                        "GET:/drive/v1/tasks", cancel);
                    string phase = PanJson.AsString(PanJson.Get(t, "phase"));
                    if (phase == "PHASE_TYPE_COMPLETE")
                    {
                        done = true;
                        break;
                    }
                    if (phase == "PHASE_TYPE_ERROR" || phase == "PHASE_TYPE_CANCELED")
                        throw new QuarkApiException("PikPak 转存失败（" + phase + "）", "restore");
                    await Task.Delay(1000, cancel);
                }
                if (!done)
                    throw new QuarkApiException("PikPak 转存任务超时", "timeout");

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
                    await Task.Delay(750, cancel);
                }
                if (copies.Count < files.Count)
                    throw new QuarkApiException("PikPak 转存副本未就绪（" + copies.Count + "/" + files.Count + "）", "notready");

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

        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "取直链");
            var links = new List<DownloadLink>();
            foreach (var f in files)
            {
                object res = await RequestAsync(HttpMethod.Get,
                    ApiBase + "/drive/v1/files/" + Uri.EscapeDataString(f.Fid)
                    + "?thumbnail_size=SIZE_SMALL", null, PathAction("/drive/v1/files/" + f.Fid), cancel);
                string url = PanJson.AsString(PanJson.GetPath(res, "links", "application/octet-stream", "url"));
                if (string.IsNullOrEmpty(url))
                    url = PanJson.AsString(PanJson.Get(res, "web_content_link"));
                if (string.IsNullOrEmpty(url))
                    throw new QuarkApiException("PikPak 未返回直链", "empty");
                links.Add(new DownloadLink
                {
                    Fid = f.Fid, DownloadUrl = url, Name = f.Name, Size = f.Size,
                });
            }
            return links;
        }

        public async Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default)
        {
            if (storedIds == null)
                return;
            foreach (string id in storedIds)
            {
                if (string.IsNullOrEmpty(id))
                    continue;
                await RequestAsync(HttpMethod.Delete,
                    ApiBase + "/drive/v1/files/" + Uri.EscapeDataString(id), null,
                    "DELETE:/drive/v1/files", cancel);
            }
        }

        public async Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default)
        {
            if (fileIds == null || fileIds.Count == 0)
                return;
            await RequestAsync(HttpMethod.Post, ApiBase + "/drive/v1/files:batchTrash",
                new Dictionary<string, object> { { "ids", fileIds } },
                "POST:/drive/v1/files:batchTrash", cancel);
        }

        public async Task<IReadOnlyList<QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default)
        {
            PanLoginGuard.RequireLogin(Kind, IsLoggedIn, "浏览我的网盘");
            var list = new List<QuarkFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string pageToken = "";
            for (int page = 0; page < 100; page++)
            {
                string pid = (string.IsNullOrEmpty(parentId) || parentId == "0") ? "" : parentId;
                string url = ApiBase + "/drive/v1/files?parent_id=" + Uri.EscapeDataString(pid)
                    + "&limit=500&thumbnail_size=SIZE_SMALL&with_audit=false"
                    + "&filters=" + Uri.EscapeDataString("{\"trashed\":{\"eq\":false}}");
                if (!string.IsNullOrEmpty(pageToken))
                    url += "&page_token=" + Uri.EscapeDataString(pageToken);
                object res = await RequestAsync(HttpMethod.Get, url, null,
                    "GET:/drive/v1/files", cancel);
                foreach (object o in PanJson.AsArray(PanJson.Get(res, "files")) ?? new object[0])
                {
                    QuarkFileEntry e = MapOwnEntry(o);
                    if (string.IsNullOrEmpty(e.Fid) || !seen.Add(e.Fid))
                        continue;
                    list.Add(e);
                }
                string next = PanJson.AsString(PanJson.Get(res, "next_page_token")) ?? "";
                if (string.IsNullOrEmpty(next) || next == pageToken)
                    break;
                pageToken = next;
            }
            return list;
        }

        /// <summary>自有网盘条目归一化：modified_time 为真实修改时间（ISO 8601）。</summary>
        internal static QuarkFileEntry MapOwnEntry(object o)
        {
            string id = PanJson.AsString(PanJson.Get(o, "id")) ?? "";
            return new QuarkFileEntry
            {
                Fid = id,
                Name = PanJson.AsString(PanJson.Get(o, "name")) ?? "",
                Size = PanJson.AsLong(PanJson.Get(o, "size")),
                IsDir = PanJson.AsString(PanJson.Get(o, "kind")) == "drive#folder",
                Token = id,
                ModifiedAtUtc = PanTime.FromIso(PanJson.Get(o, "modified_time")),
            };
        }

        public async Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default)
        {
            if (!IsLoggedIn)
                return new PanSpaceInfo();
            try
            {
                object res = await RequestAsync(HttpMethod.Get, ApiBase + "/drive/v1/about", null,
                    "GET:/drive/v1/about", cancel);
                object quota = PanJson.Get(res, "quota");
                return new PanSpaceInfo
                {
                    Total = PanJson.AsLong(PanJson.Get(quota, "limit")),
                    Used = PanJson.AsLong(PanJson.Get(quota, "usage")),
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
                _loginState = PanLoginState.Expired("没有 refresh_token");
                _lastError = _loginState.Reason;
                return (false, "");
            }
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, UserBase + "/v1/user/me");
                await RefreshAsync(cancel);
                AddBaseHeaders(req);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
                HttpResponseMessage resp = await SendAsync(req, cancel);
                object obj = PanJson.Deserialize(await resp.Content.ReadAsStringAsync());
                if (!resp.IsSuccessStatusCode)
                    throw new QuarkApiException("PikPak 校验失败", "401", null, (int)resp.StatusCode);
                _userId = PanJson.AsString(PanJson.Get(obj, "sub")) ?? _userId;
                if (string.IsNullOrEmpty(_sub))
                    _sub = _userId;
                _nick = PanJson.AsString(PanJson.Get(obj, "name")) ?? _userId;
                _loginState = PanLoginState.Ok(_nick);
                _lastError = "";
                return (true, _nick);
            }
            catch (Exception ex)
            {
                _loginState = PanLoginClassifier.FromPikPakException(ex);
                _lastError = _loginState.Reason;
                NotifyDiag("校验失败：" + ex.Message + " rt=" + Fingerprint(_refreshToken));
                return (false, "");
            }
        }

        public async Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default)
        {
            try
            {
                string url = ApiBase + "/drive/v1/share?share_id=" + Uri.EscapeDataString(shareRef.ShareId)
                    + "&limit=1&thumbnail_size=SIZE_SMALL";
                if (shareRef.HasPasscode)
                    url += "&pass_code=" + Uri.EscapeDataString(shareRef.Passcode);
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                AddBaseHeaders(req);
                HttpResponseMessage resp = await SendAsync(req, cancel);
                object obj = PanJson.Deserialize(await resp.Content.ReadAsStringAsync());
                if (!resp.IsSuccessStatusCode)
                    throw new QuarkApiException("HTTP " + (int)resp.StatusCode,
                        PanJson.AsString(PanJson.Get(obj, "error")), null, (int)resp.StatusCode);
                if (string.IsNullOrEmpty(PanJson.AsString(PanJson.Get(obj, "pass_code_token"))))
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = "可能需要提取码，暂时判断不了",
                    };
                return new ShareProbeResult { Status = ShareProbeStatus.Alive };
            }
            catch (QuarkApiException ex)
            {
                return ShareProbeClassifier.FromApiException(ex, DisplayName);
            }
            catch (Exception ex)
            {
                return new ShareProbeResult
                {
                    Status = ShareProbeStatus.Unknown,
                    Reason = "网络没通（境外接口需可达）：" + ex.Message,
                };
            }
        }

        /// <summary>账号 + 密码登录（静态，不依赖实例）：先 shield/captcha/init 拿 captcha_token （url 非空 = 服务端要求人机验证，直接抛），再 /v1/auth/signin 换 (refre…</summary>
        public static async Task<(string refreshToken, string sub)> LoginAsync(
            string username, string password, string deviceId, CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(deviceId))
                deviceId = Guid.NewGuid().ToString("N");
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            NetworkOptions.ApplyTo(handler);
            using (handler)
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) })
            {
                // ① 申请登录动作的 captcha_token。
                var initReq = new HttpRequestMessage(HttpMethod.Post, UserBase + "/v1/shield/captcha/init");
                initReq.Content = new StringContent(PanJson.Serialize(new Dictionary<string, object>
                {
                    { "client_id", ClientId },
                    { "device_id", deviceId },
                    { "action", "POST:https://user.mypikpak.com/v1/auth/signin" },
                    { "captcha_token", "" },
                    { "meta", new Dictionary<string, object>
                        {
                            { "username", username ?? "" },
                        } },
                }), Encoding.UTF8, "application/json");
                initReq.Headers.TryAddWithoutValidation("User-Agent", Ua);
                initReq.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
                initReq.Headers.TryAddWithoutValidation("X-Client-Id", ClientId);
                HttpResponseMessage initResp = await SendStaticAsync(http, initReq, cancel);
                object initObj = PanJson.Deserialize(await initResp.Content.ReadAsStringAsync());
                if (!initResp.IsSuccessStatusCode)
                    throw new QuarkApiException(
                        PanJson.AsString(PanJson.Get(initObj, "error_description")) ?? "PikPak 验证码申请失败",
                        PanJson.AsString(PanJson.Get(initObj, "error")), null, (int)initResp.StatusCode);
                string verifyUrl = PanJson.AsString(PanJson.Get(initObj, "url"));
                if (!string.IsNullOrEmpty(verifyUrl))
                    throw new QuarkApiException("PikPak 需人机验证，请稍后重试或更换网络环境", "captcha_required");
                string captchaToken = PanJson.AsString(PanJson.Get(initObj, "captcha_token")) ?? "";

                // ② 账密换令牌。
                var signinReq = new HttpRequestMessage(HttpMethod.Post, UserBase + "/v1/auth/signin");
                signinReq.Content = new StringContent(PanJson.Serialize(new Dictionary<string, object>
                {
                    { "client_id", ClientId },
                    { "client_secret", ClientSecret },
                    { "grant_type", "password" },
                    { "username", username ?? "" },
                    { "password", password ?? "" },
                    { "captcha_token", captchaToken },
                }), Encoding.UTF8, "application/json");
                signinReq.Headers.TryAddWithoutValidation("User-Agent", Ua);
                signinReq.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
                signinReq.Headers.TryAddWithoutValidation("X-Client-Id", ClientId);
                HttpResponseMessage resp = await SendStaticAsync(http, signinReq, cancel);
                object obj = PanJson.Deserialize(await resp.Content.ReadAsStringAsync());
                if (!resp.IsSuccessStatusCode)
                    throw new QuarkApiException(
                        PanJson.AsString(PanJson.Get(obj, "error_description")) ?? "PikPak 登录失败",
                        PanJson.AsString(PanJson.Get(obj, "error")), null, (int)resp.StatusCode);
                string rt = PanJson.AsString(PanJson.Get(obj, "refresh_token"));
                if (string.IsNullOrEmpty(rt))
                    throw new QuarkApiException("PikPak 未返回 refresh_token", "empty");
                string sub = PanJson.AsString(PanJson.Get(obj, "sub")) ?? "";
                return (rt, sub);
            }
        }

        public async Task<int> PurgeLegacyTempFoldersAsync(CancellationToken cancel = default)
        {
            if (!IsLoggedIn) return 0;
            IReadOnlyList<QuarkFileEntry> root;
            try { root = await ListOwnDirAsync("", cancel).ConfigureAwait(false); }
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
            _refreshGate.Dispose();
        }
    }
}
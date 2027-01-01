// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// XunleiClient partial（拆分自 XunleiClient.cs）：HTTP 发送、验证码、令牌续期与 JSON 解析辅助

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
    public sealed partial class XunleiClient : IPanProvider, IPanLoginStateSource, IPanShareSaver
{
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

        /// <summary>诊断用掩码：保留前 4 位（够区分是哪个，不足以冒用）。</summary>
        internal static string Mask(string v)
        {
            if (string.IsNullOrEmpty(v)) return "(空)";
            return v.Length <= 8 ? "***" : v.Substring(0, 4) + "***";
        }

        /// <summary>诊断出口（取链部分失败等），由上层挂到日志（只进 GeZi.log 与诊断包）。</summary>
        public static Action<string> DiagSink { get; set; }

        private static void Report(string msg)
        {
            try
            {
                Action<string> sink = DiagSink;
                if (sink != null)
                    sink(msg);
            }
            catch
            {
                // 诊断坏勿影响取链
            }
        }

        private Task<object> GetJsonAsync(string url, Dictionary<string, string> query,
            CancellationToken cancel)
        {
            return SendWithCaptchaAsync(url, query, HttpMethod.Get, null, cancel);
        }

        /// <summary>发 POST（JSON body）。</summary>
        private Task<object> PostJsonAsync(string path, object body, CancellationToken cancel)
        {
            return SendWithCaptchaAsync(_apiBase + path, null, HttpMethod.Post,
                PanJson.Serialize(body), cancel);
        }

        /// <summary>带 captcha 自动重试的请求。</summary>
        /// <summary>用 refresh_token 静默换一次 pan_token（纯 HTTP，不开网页、不新增登录设备）。</summary>
        private async Task<bool> TryRenewTokenAsync(CancellationToken cancel)
        {
            if (string.IsNullOrEmpty(_refreshToken) && string.IsNullOrEmpty(_webRefreshToken))
                return false;
            try
            {
                using (var svc = new XunleiLoginService(_deviceId))
                {
                    XunleiLoginResult r = null;
                    bool fromWeb = false;
                    if (!string.IsNullOrEmpty(_refreshToken))
                        r = await svc.RefreshAsync(_refreshToken, cancel).ConfigureAwait(false);
                    if ((r == null || !r.Ok) && !string.IsNullOrEmpty(_webRefreshToken))
                    {
                        r = await svc.RefreshWebAsync(_webRefreshToken, _deviceId, cancel)
                            .ConfigureAwait(false);
                        fromWeb = true;
                    }
                    if (r == null || !r.Ok || string.IsNullOrEmpty(r.AccessToken))
                        return false;

                    _panToken = r.AccessToken;
                    if (!string.IsNullOrEmpty(svc.DeviceId))
                        _deviceId = svc.DeviceId;
                    var cb = TokenRenewed;
                    if (cb != null)
                    {
                        try { cb(r.AccessToken, r.RefreshToken ?? "", fromWeb); }
                        catch
                        {
                            // 宿主落盘失败不该让已经换到的新 token 作废，本次请求继续用。
                        }
                    }
                    Diag("[迅雷] 请求遇 401，已用 refresh_token 自动续期");
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diag("[迅雷] 自动续期失败：" + ex.Message);
                return false;
            }
        }

        private async Task<object> SendWithCaptchaAsync(string url, Dictionary<string, string> query,
            HttpMethod method, string jsonBody, CancellationToken cancel, bool allowTokenRenew = true)
        {
            // 2026-11-15 修：query 的 device_id 是构造时副本，换 _deviceId 不更新
            // ⇒ header 新、query 旧→device not match；每次换号须同改 query。
            SyncDeviceIdInQuery(query, _deviceId);

            // 设备号空⇒首撞 "device_id is empty"（非 captcha_required，
            // 进不了换盾流程）⇒先取 captcha 并带回设备号。
            if (string.IsNullOrEmpty(_deviceId) && CaptchaRefresher != null)
            {
                try
                {
                    var got0 = await CaptchaRefresher(ResolveClientId()).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(got0.deviceId))
                        _deviceId = got0.deviceId;
                    if (!string.IsNullOrEmpty(got0.captcha))
                        _captchaToken = got0.captcha;
                }
                catch { /* 预取设备号 / 验证码失败就按空值继续：第一发会以服务端的 device_id 错误失败，进不了换盾流程。 */ }
                SyncDeviceIdInQuery(query, _deviceId);
            }

            string full = BuildUrl(url, query);

            SendOutcome first;
            try
            {
                first = await SendOnceAsync(full, method, jsonBody, cancel).ConfigureAwait(false);
            }
            catch (QuarkApiException ex) when (ex.HttpStatus == 401
                                               && allowTokenRenew
                                               && !_tokenRenewTried)
            {
                // 2026-12-20：token 过期不再让用户去点「续期」——先静默换一次再重发。
                // 实例级只做一次：新 token 仍 401 说明 refresh_token 也废了，直接抛。
                _tokenRenewTried = true;
                if (!await TryRenewTokenAsync(cancel).ConfigureAwait(false))
                    throw;
                return await SendWithCaptchaAsync(url, query, method, jsonBody, cancel, false)
                    .ConfigureAwait(false);
            }
            if (!first.NeedsCaptcha)
                return first.Payload;

            Diag("[迅雷] 接口要求验证码：" + method.Method + " " + UrlPathOf(url)
                + "；当前 captcha=" + Mask(_captchaToken)
                + " clientId=" + Mask(ResolveClientId())
                + " deviceId=" + Mask(_deviceId));

            // 首选网页：仅网页 captcha 认网页 pan_token。
            // 须同换网页 deviceid（wdi10.<64hex>），否则 device not match。
            string action = method.Method + ":" + UrlPathOf(url);
            string fresh = null;
            string altDeviceId = null;

            // captcha 按 client_id 分体系：网页 token 认网页 captcha，App token 认 App。
            // 先走同体系，失败再试另一条；顺序反则「登录成功列不了目录」。
            bool appToken = IsAppToken();

            if (appToken)
                fresh = await InitCaptchaAsync(action, cancel).ConfigureAwait(false);

            if (string.IsNullOrEmpty(fresh) && CaptchaRefresher != null)
            {
                try
                {
                    // 须传 token 自声明的 client_id（aud）：localStorage 键 captcha_<clientId>，
                    // 写死默认值在 aud 不同时读不到 captcha。
                    var got = await CaptchaRefresher(ResolveClientId()).ConfigureAwait(false);
                    if (got.captcha != null && got.captcha.Length > 0)
                    {
                        fresh = got.captcha;
                        if (!string.IsNullOrEmpty(got.deviceId))
                        {
                            _deviceId = got.deviceId;
                            // query 副本须同换，否则与 header 冲突。
                            SyncDeviceIdInQuery(query, _deviceId);
                            full = BuildUrl(url, query);
                        }
                        altDeviceId = string.IsNullOrEmpty(got.altDeviceId) ? null : got.altDeviceId;
                    }
                }
                catch { /* 网页路线刷新验证码失败就继续用旧值：下面 fresh 为空会退回 InitCaptcha 并带出失败原因。 */ }
            }

            // 另一体系兜底（网页 captcha 取不到时）
            if (string.IsNullOrEmpty(fresh) && !appToken)
                fresh = await InitCaptchaAsync(action, cancel).ConfigureAwait(false);

            if (string.IsNullOrEmpty(fresh))
            {
                // 须带「为何申请不到」：旧仅报「自动申请失败」，
                // 用户看不出未登录/风控/网络。
                string why = string.IsNullOrEmpty(_lastCaptchaError) ? "" : "（" + _lastCaptchaError + "）";
                Diag("[迅雷] captcha 刷新失败：" + (_lastCaptchaError ?? "") + "；clientId=" + Mask(ResolveClientId()));
                throw new QuarkApiException("迅雷云盘要求验证码，但自动申请 captcha_token 失败"
                    + why + "：" + Truncate(first.ErrorText, 200));
            }

            _captchaToken = fresh;
            Diag("[迅雷] captcha 已刷新：token=" + Mask(fresh) + "；deviceId=" + Mask(_deviceId)
                + "；备用设备号=" + Mask(altDeviceId));
            SendOutcome second = await SendOnceAsync(full, method, jsonBody, cancel).ConfigureAwait(false);
            if (!second.NeedsCaptcha)
                return second.Payload;

            // 网页设备号在 localStorage 与 Cookie 两份不同；
            // device not match 认签发 captcha 那份；首败换另一份，YunX 用 Cookie 版。
            if (!string.IsNullOrEmpty(altDeviceId) && altDeviceId != _deviceId)
            {
                _deviceId = altDeviceId;
                SyncDeviceIdInQuery(query, _deviceId);
                full = BuildUrl(url, query);
                SendOutcome third = await SendOnceAsync(full, method, jsonBody, cancel).ConfigureAwait(false);
                if (!third.NeedsCaptcha)
                    return third.Payload;
                second = third;
            }

            Diag("[迅雷] 换盾后仍被拒：" + DescribeCaptchaFailure(second.ErrorText));
            throw new QuarkApiException("迅雷云盘验证码刷新后仍失败："
                + DescribeCaptchaFailure(second.ErrorText));
        }

        /// <summary>一次 GET 的结果：成功则带 ，否则带错误信息。</summary>
        private sealed class SendOutcome
        {
            public object Payload;
            public bool NeedsCaptcha;
            public string ErrorText = "";
        }

        /// <summary>发一次 GET 并判定结果。</summary>
        private Task<SendOutcome> SendOnceAsync(string full, CancellationToken cancel)
        {
            return SendOnceAsync(full, HttpMethod.Get, null, cancel);
        }

        /// <summary>发请求并判定结果：对 429 / 5xx / 网络抖动做有限退避重试。</summary>
        private async Task<SendOutcome> SendOnceAsync(string full, HttpMethod method, string jsonBody,
            CancellationToken cancel)
        {
            const int MaxAttempts = 3;

            for (int attempt = 1; ; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    return await SendRawAsync(full, method, jsonBody, cancel).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (QuarkApiException ex)
                {
                    int status = ex.HttpStatus ?? 0;
                    if (!GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(status) || attempt >= MaxAttempts)
                        throw;

                    Report(string.Format("迅雷接口 HTTP {0}，第 {1}/{2} 次失败，退避后重试", status, attempt, MaxAttempts));
                    await GeZi.Core.Support.RetryPolicy.BackoffAsync(attempt, cancel).ConfigureAwait(false);
                }
                catch (Exception ex) when (GeZi.Core.Support.RetryPolicy.IsTransportIo(ex))
                {
                    if (attempt >= MaxAttempts)
                        throw;

                    Report(string.Format("迅雷接口网络异常（{0}），第 {1}/{2} 次失败，退避后重试",
                        ex.GetType().Name, attempt, MaxAttempts));
                    await GeZi.Core.Support.RetryPolicy.BackoffAsync(attempt, cancel).ConfigureAwait(false);
                }
            }
        }

        /// <summary>真正发一次请求（不含重试）。</summary>
        private async Task<SendOutcome> SendRawAsync(string full, HttpMethod method, string jsonBody,
            CancellationToken cancel)
        {
            using (var req = new HttpRequestMessage(method, full))
            {
                if (jsonBody != null)
                    req.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", XunleiConstants.ApiUa);
                req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
                req.Headers.TryAddWithoutValidation("Referer", XunleiConstants.Referer);
                req.Headers.TryAddWithoutValidation("Origin", XunleiConstants.Origin);
                req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
                req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
                req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-site");
                // 设备号入头：captcha/init 与 pan 接口按它认设备，须同签发 token 那台（取 deviceid Cookie）。
                // 实测加不加 X-Device-Id 都 401，非 captcha_required 因；真因缺 captcha_token，GetJsonAsync 自动补。
                if (!string.IsNullOrEmpty(_deviceId))
                    req.Headers.TryAddWithoutValidation("X-Device-Id", _deviceId);
                req.Headers.TryAddWithoutValidation("X-Client-Version", XunleiConstants.ClientVersion);

                if (!string.IsNullOrEmpty(_panToken))
                    req.Headers.TryAddWithoutValidation(
                        XunleiConstants.AuthorizationHeader, "Bearer " + _panToken);
                if (!string.IsNullOrEmpty(_captchaToken))
                    req.Headers.TryAddWithoutValidation(
                        XunleiConstants.CaptchaTokenHeader, _captchaToken);

                using (var resp = await _http.SendAsync(req, cancel).ConfigureAwait(false))
                {
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var outcome = new SendOutcome { ErrorText = text ?? "" };

                    var obj = PanJson.Deserialize(text);
                    string err = obj == null ? "" :
                        (PanJson.AsString(PanJson.Get(obj, "error")) ?? "");
                    if (err == "captcha_required" || err == "captcha_invalid")
                    {
                        outcome.NeedsCaptcha = true;
                        return outcome;
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        // 带 HTTP 状态：401=凭据拒，5xx/429=稍后重试，
                        // 上层勿靠文本猜（T66）。
                        throw new QuarkApiException(string.Format(
                            "迅雷云盘接口返回 HTTP {0}：{1}",
                            (int)resp.StatusCode, Truncate(text, 200)),
                            null, null, (int)resp.StatusCode);
                    }

                    if (obj == null)
                        throw new QuarkApiException("迅雷云盘接口返回无法解析：" + Truncate(text, 200));

                    outcome.Payload = obj;
                    return outcome;
                }
            }
        }

        /// <summary>申请一个新的 captcha_token。</summary>
        private async Task<string> InitCaptchaAsync(string action, CancellationToken cancel)
        {
            // 串行化：并发申请耗风控且互覆 _captchaToken。
            await _captchaGate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                _lastCaptchaError = "";
                // 2026-12-27：App 路线（安卓协议）的 captcha_sign 必须用 32 位 hex 安卓设备号；
                // 旧版用网页设备号 wdi10.… 算签名 → 服务端 400 invalid captcha_sign（detail: device not match）。
                // 调用方传了 appDeviceId 就用它；没传时回退 _deviceId（兼容旧调用/测试）。
                string appDev = !string.IsNullOrEmpty(_appDeviceId) ? _appDeviceId : _deviceId;
                if (string.IsNullOrEmpty(appDev))
                {
                    _lastCaptchaError = "缺少 App 设备号（无法走 App 验证码路线）";
                    return "";
                }
                string ts = XunleiProtocol.NowTimestamp();
                var body = new Dictionary<string, object>
                {
                    { "client_id", XunleiConstants.AppClientId },
                    { "action", action },
                    { "device_id", appDev },
                    { "redirect_uri", "xlaccsdk01://xunlei.com/callback?state=harbor" },
                    { "meta", new Dictionary<string, object>
                        {
                            { "client_version", XunleiConstants.AppVersion },
                            { "package_name", XunleiConstants.AppPackageName },
                            { "timestamp", ts },
                            { "captcha_sign", XunleiProtocol.CaptchaSign(appDev, ts) },
                            { "user_id", ResolveUserId() },
                        }
                    },
                    { "captcha_token", _captchaToken ?? "" },
                };

                using (var req = new HttpRequestMessage(HttpMethod.Post,
                    _authBase + "/v1/shield/captcha/init"))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", XunleiConstants.AppUa);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json;charset=UTF-8");
                    req.Headers.TryAddWithoutValidation("X-Client-Id", XunleiConstants.AppClientId);
                    req.Headers.TryAddWithoutValidation("X-Device-Id", appDev);
                    req.Headers.TryAddWithoutValidation("X-Client-Version", XunleiConstants.AppVersion);
                    req.Content = new StringContent(PanJson.Serialize(body),
                        System.Text.Encoding.UTF8, "application/json");

                    using (var resp = await _http.SendAsync(req, cancel).ConfigureAwait(false))
                    {
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            // 原不看状态码，把取不到 captcha_token 压成空串，
                            // 用户看不出未登录/风控/网络。
                            _lastCaptchaError = "HTTP " + (int)resp.StatusCode + "："
                                                + XunleiSafeReason(text);
                            return "";
                        }
                        var obj = PanJson.Deserialize(text);
                        string token = PanJson.AsString(PanJson.Get(obj, "captcha_token")) ?? "";
                        if (string.IsNullOrEmpty(token))
                            _lastCaptchaError = "服务端没有返回 captcha_token：" + XunleiSafeReason(text);
                        return token;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _lastCaptchaError = "已取消";
                throw;
            }
            catch (Exception ex)
            {
                // 保留原因，勿静默空串
                _lastCaptchaError = ex.Message ?? "未知错误";
                return "";
            }
            finally
            {
                try { _captchaGate.Release(); } catch { /* 验证码请求的并发闸门：Release 失败不能覆盖本次申请结果（成功或 _lastCaptchaError 已写好）。 */ }
            }
        }

        /// <summary>从失败响应里抽一句安全的原因：只取 JSON 的错误字段，绝不回吐原文 （captcha 响应里可能带 token）。</summary>
        private static string XunleiSafeReason(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "服务端未给出原因";
            try
            {
                var obj = PanJson.Deserialize(text);
                if (obj != null)
                {
                    string msg = PanJson.AsString(PanJson.Get(obj, "error_description"))
                                 ?? PanJson.AsString(PanJson.Get(obj, "errorDesc"))
                                 ?? PanJson.AsString(PanJson.Get(obj, "error"))
                                 ?? PanJson.AsString(PanJson.Get(obj, "message")) ?? "";
                    string detail = PanJson.AsString(PanJson.Get(obj, "detail")) ?? "";
                    if (!string.IsNullOrEmpty(detail))
                        msg = string.IsNullOrEmpty(msg) ? detail : (msg + "（" + detail + "）");
                    if (!string.IsNullOrEmpty(msg))
                        return msg;
                }
            }
            catch
            {
                // 不是 JSON，走兜底
            }
            return "服务端未给出原因";
        }

        /// <summary>从 access_token 的 JWT payload 里取 sub/user_id。</summary>
        private string ResolveUserId()
        {
            if (!string.IsNullOrEmpty(_userId))
                return _userId;
            try
            {
                var obj = DecodeJwtPayload(_panToken);
                _userId = PanJson.AsString(PanJson.Get(obj, "sub"))
                          ?? PanJson.AsString(PanJson.Get(obj, "user_id")) ?? "";
                return _userId;
            }
            catch
            {
                return "";
            }
        }

        /// <summary>当前 pan_token 是否来自 App（手机号账号登录）体系。</summary>
        private bool IsAppToken()
        {
            return string.Equals(ResolveClientId(), XunleiConstants.AppClientId,
                StringComparison.Ordinal);
        }

        /// <summary>从 access_token 的 JWT payload 里取 aud 当 client_id。</summary>
        private string ResolveClientId()
        {
            if (!string.IsNullOrEmpty(_clientId))
                return _clientId;
            try
            {
                var obj = DecodeJwtPayload(_panToken);
                string aud = PanJson.AsString(PanJson.Get(obj, "aud"));
                if (string.IsNullOrEmpty(aud))
                {
                    // aud 为数组时取首个
                    var arr = PanJson.AsArray(PanJson.Get(obj, "aud"));
                    if (arr != null && arr.Length > 0)
                        aud = PanJson.AsString(arr[0]);
                }
                _clientId = string.IsNullOrEmpty(aud) ? XunleiConstants.ClientId : aud;
                return _clientId;
            }
            catch
            {
                _clientId = XunleiConstants.ClientId;
                return _clientId;
            }
        }

        /// <summary>解出 JWT 的 payload 对象；不是 JWT 或解析失败返回 null。</summary>
        private static object DecodeJwtPayload(string token)
        {
            string t = token ?? "";
            int d1 = t.IndexOf('.');
            if (d1 < 0) return null;
            int d2 = t.IndexOf('.', d1 + 1);
            if (d2 < 0) return null;

            string payload = t.Substring(d1 + 1, d2 - d1 - 1)
                              .Replace('-', '+').Replace('_', '/');
            int pad = payload.Length % 4;
            if (pad == 2) payload += "==";
            else if (pad == 3) payload += "=";

            string json = System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(payload));
            return PanJson.Deserialize(json);
        }

        /// <summary>把完整 URL 还原成 /drive/v1/about 这种路径（captcha 的 action 要用）。</summary>
        private static string UrlPathOf(string url)
        {
            try
            {
                int i = url.IndexOf("://", StringComparison.Ordinal);
                if (i >= 0)
                {
                    int slash = url.IndexOf('/', i + 3);
                    if (slash < 0) return "/";
                    url = url.Substring(slash);
                }
                int q = url.IndexOf('?');
                if (q >= 0) url = url.Substring(0, q);
                return url;
            }
            catch
            {
                return "/";
            }
        }

        /// <summary>把 query 里那份 device_id 副本同步成当前的 。</summary>
        private static void SyncDeviceIdInQuery(Dictionary<string, string> query, string deviceId)
        {
            if (query == null || string.IsNullOrEmpty(deviceId))
                return;
            if (query.ContainsKey(XunleiConstants.DeviceIdParam))
                query[XunleiConstants.DeviceIdParam] = deviceId;
        }

        private static string BuildUrl(string baseUrl, Dictionary<string, string> query)
        {
            if (query == null || query.Count == 0)
                return baseUrl;

            var sb = new System.Text.StringBuilder(baseUrl);
            char sep = baseUrl.IndexOf('?') >= 0 ? '&' : '?';
            foreach (var kv in query)
            {
                if (string.IsNullOrEmpty(kv.Value))
                    continue;
                sb.Append(sep).Append(Uri.EscapeDataString(kv.Key))
                  .Append('=').Append(Uri.EscapeDataString(kv.Value));
                sep = '&';
            }
            return sb.ToString();
        }

        /// <summary>迅雷返回的 40 位 hash（GCID）不是 MD5：只有合法 32 位十六进制才写入 Md5，否则 null。</summary>
        private static string NormalizeMd5OrNull(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string s = value.Trim();
            if (s.Length != 32) return null;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!hex) return null;
            }
            return s;
        }

        internal static PanFileEntry NormalizeEntry(object it)
        {
            var d = PanJson.AsDict(it);
            if (d == null)
                return new PanFileEntry { Fid = "", Name = "", Size = 0 };

            string kind = PanJson.AsString(PanJson.Get(d, "kind")) ?? "";
            return new PanFileEntry
            {
                Fid = PanJson.AsString(PanJson.Get(d, "id"))
                      ?? PanJson.AsString(PanJson.Get(d, "file_id")) ?? "",
                Name = PanJson.AsString(PanJson.Get(d, "name")) ?? "",
                Size = PanJson.AsLong(PanJson.Get(d, "size")),
                IsDir = string.Equals(kind, "drive#folder", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(kind, "folder", StringComparison.OrdinalIgnoreCase),
                Token = PanJson.AsString(PanJson.Get(d, "id")) ?? "",
                Md5 = NormalizeMd5OrNull(PanJson.AsString(PanJson.Get(d, "hash"))),
                // 2026-12-04：分享条目或自带直链。
                // 2026-12-23：先取 link.url（原始文件链），再回退 web_content_link（限速链）。
                DirectUrl = PanJson.AsString(PanJson.GetPath(d, "link", "url"))
                            ?? PanJson.AsString(PanJson.Get(d, "web_content_link")),
                ModifiedAtUtc = PanTime.FromIso(PanJson.Get(d, "modified_time")),
            };
        }

        /// <summary>把验证码失败的响应体压成一句能定位问题的话。</summary>
        private static string DescribeCaptchaFailure(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "(服务端无返回)";

            var parts = new List<string>();
            string err = PickJsonField(raw, "error");
            string desc = PickJsonField(raw, "error_description");
            string detail = PickJsonField(raw, "detail");
            // 判据或在 error_details[].message，外层 detail 可空
            if (string.IsNullOrEmpty(detail)) detail = PickJsonField(raw, "message");

            if (!string.IsNullOrEmpty(err)) parts.Add("error=" + err);
            if (!string.IsNullOrEmpty(desc)) parts.Add("说明=" + desc);
            if (!string.IsNullOrEmpty(detail)) parts.Add("detail=" + detail);

            if (parts.Count == 0) return Truncate(raw, 200);
            return Truncate(string.Join("；", parts.ToArray()), 300);
        }

        /// <summary>从 JSON 文本里取一个字符串字段（不引入反序列化：这里只需要几个短字段）。</summary>
        private static string PickJsonField(string json, string name)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(name)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(json,
                @"""" + System.Text.RegularExpressions.Regex.Escape(name) + @"""\s*:\s*""([^""]*)""");
            return m.Success ? UnescapeJson(m.Groups[1].Value) : null;
        }

        /// <summary>把 JSON 的 \uXXXX 转义还原成字符（服务端有时整段转义，直接显示会是一串 \u9a8c）。</summary>
        private static string UnescapeJson(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf("\\u", StringComparison.Ordinal) < 0) return s;
            return System.Text.RegularExpressions.Regex.Replace(s, @"\\u([0-9a-fA-F]{4})",
                m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }
    }
}

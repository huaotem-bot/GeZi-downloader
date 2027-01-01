// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// AliyunClient partial（拆分自 AliyunClient.cs）：令牌刷新、设备会话、任务轮询与 JSON 辅助

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Core.Api;
using GeZi.Providers.Shared;

namespace GeZi.Providers.Aliyun
{
    public sealed partial class AliyunClient : IPanProvider, IPanLoginStateSource
{
        /// <summary>列目录 / 取直链应当使用的 drive_id：资源盘优先，取不到才回退备份盘。</summary>
        private string OwnDriveId
        {
            get
            {
                if (!string.IsNullOrEmpty(_resourceDriveId))
                    return _resourceDriveId;
                return _driveId ?? "";
            }
        }

        /// <summary>取 ，但**空值时直接抛中文异常**。</summary>
        private string RequireOwnDriveId()
        {
            string id = OwnDriveId;
            if (string.IsNullOrEmpty(id))
                throw new QuarkApiException(
                    "阿里云盘没有取到盘 id（资源盘和备份盘都为空），无法继续。"
                    + "请点「验证登录态」；仍失败请重新登录。");
            return id;
        }

        // ---------------- 鉴权 ----------------

        /// <summary>用 refresh_token 换 access_token。</summary>
        /// <summary>用 refresh_token 静默换一次 access_token（纯 HTTP，不开网页、不新增阿里后台的网页设备记录）。</summary>
        public async Task<bool> TrySilentRefreshAsync(CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(_refreshToken))
                return false;
            try
            {
                await EnsureAccessTokenAsync(cancel).ConfigureAwait(false);
                return !string.IsNullOrEmpty(_accessToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 换不到只代表 refresh_token 也失效了，交给调用方决定是否重新登录。
                return false;
            }
        }

        public async Task EnsureAccessTokenAsync(CancellationToken cancel = default)
        {
            if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiresAt)
                return;            if (string.IsNullOrEmpty(_refreshToken))
            {
                // 只有短期 access_token 且已过期：没有续期凭据，只能请用户重登。
                if (!string.IsNullOrEmpty(_webAccessToken))
                    throw new QuarkApiException(
                        "阿里云盘登录已过期：网页只提供了短期令牌（无 refresh_token），请重新登录。");
                throw new QuarkApiException("阿里云盘未登录：缺少 refresh_token。");
            }

            // 并发换 token 会互相踩（refresh_token 单次有效），必须串行化。
            await _tokenGate.WaitAsync(cancel).ConfigureAwait(false);
            bool entered = true;

            try
            {
                // 双重检查：等闸门期间可能已经有别的调用换好了。
                if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiresAt)
                    return;

                object res = null;
                string lastError = null;

                // 1) 新版 OAuth 端点（官方页面当前使用）
                try
                {
                    var oauthBody = new Dictionary<string, object>
                    {
                        { "client_id", AliyunConstants.WebClientId },
                        { "grant_type", "refresh_token" },
                        { "refresh_token", _refreshToken },
                    };
                    res = await PostJsonAsync(AliyunConstants.OpenAuthBase + "/oauth/access_token",
                        oauthBody, null, cancel, allowTokenRefresh: false).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(PanJson.AsString(PanJson.Get(res, "access_token"))))
                        res = null;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    res = null;
                }

                // 2) 旧端点回退
                if (res == null)
                {
                    try
                    {
                        var body = new Dictionary<string, object>
                        {
                            { "refresh_token", _refreshToken },
                            { "grant_type", "refresh_token" },
                        };
                        res = await PostJsonAsync(_authBase + "/v2/account/token",
                            body, null, cancel, allowTokenRefresh: false).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(PanJson.AsString(PanJson.Get(res, "access_token"))))
                            res = null;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                        res = null;
                    }
                }

                string newAccess = res == null ? null : PanJson.AsString(PanJson.Get(res, "access_token"));
                if (string.IsNullOrEmpty(newAccess))
                {
                    string msg = res == null
                        ? (lastError ?? "换 token 请求失败")
                        : (PanJson.AsString(PanJson.Get(res, "message"))
                           ?? PanJson.AsString(PanJson.Get(res, "error_description")) ?? "未知错误");
                    string errCode = res == null ? null
                        : (PanJson.AsString(PanJson.Get(res, "code"))
                           ?? PanJson.AsString(PanJson.Get(res, "error")));
                    // 带上 OAuth 错误码（invalid_grant 等）：上层据此判定"必须重登"，
                    // 而不是把一次网络失败也当成令牌过期。
                    throw new QuarkApiException("阿里云盘刷新登录态失败：" + msg
                        + "（refresh_token 可能已过期，需重新登录）。", errCode);
                }

                _accessToken = newAccess;

                // 服务端可能下发新的 refresh_token，必须接住
                string rotated = PanJson.AsString(PanJson.Get(res, "refresh_token"));
                if (!string.IsNullOrEmpty(rotated))
                    _refreshToken = rotated;

                string driveId = PanJson.AsString(PanJson.Get(res, "default_drive_id"));
                if (!string.IsNullOrEmpty(driveId))
                    _driveId = driveId;

                long expiresIn = PanJson.AsLong(PanJson.Get(res, "expires_in"));
                // 提前 5 分钟过期，避免边界上拿到刚失效的 token
                _accessTokenExpiresAt = expiresIn > 300
                    ? DateTime.UtcNow.AddSeconds(expiresIn - 300)
                    : DateTime.UtcNow.AddSeconds(60);
            }
            finally
            {
                if (entered)
                {
                    try { _tokenGate.Release(); } catch { /* 取 token 的并发闸门：Release 失败（已满 / 已释放）不能覆盖 token 已刷新成功的结果。 */ }
                }
            }
        }

        /// <summary>校验登录态并取昵称。</summary>
        public async Task<(bool ok, string nick)> ValidateAsync(CancellationToken cancel = default)
        {
            LoginState = PanLoginState.Unknown("正在校验登录态");
            try
            {
                await EnsureAccessTokenAsync(cancel).ConfigureAwait(false);
                _driveNote = "";
                var res = await PostJsonAsync(_apiBase + "/v2/user/get",
                    new Dictionary<string, object>(), _accessToken, cancel).ConfigureAwait(false);

                string nick = PanJson.AsString(PanJson.Get(res, "nick_name"))
                              ?? PanJson.AsString(PanJson.Get(res, "name")) ?? "";
                _accountName = nick;
                // 头像：实测字段叫 avatar（绝对 URL）；顺带兼容几个别名，
                // 万一官方改名也不用再改一次。取不到就留空 → 界面回退首字头像。
                string av = PanJson.AsString(PanJson.Get(res, "avatar"))
                            ?? PanJson.AsString(PanJson.Get(res, "avatar_url"))
                            ?? PanJson.AsString(PanJson.Get(res, "avatarUrl"))
                            ?? PanJson.AsString(PanJson.Get(res, "icon"));
                _avatarUrl = av ?? "";

                // 设备签名要用 user_id，列自有网盘要用 default_drive_id ——
                // 两者都藏在这个响应里，漏取会让后续所有签名/列目录请求失败。
                string uid = PanJson.AsString(PanJson.Get(res, "user_id")) ?? "";
                if (!string.IsNullOrEmpty(uid))
                    _userId = uid;

                string did = PanJson.AsString(PanJson.Get(res, "default_drive_id")) ?? "";
                if (!string.IsNullOrEmpty(did))
                    _driveId = did;

                // 2026-12-05：取链韠 PDS 域名需要区域标识（如 bj29）
                string dom = PanJson.AsString(PanJson.Get(res, "domain_id")) ?? "";
                if (!string.IsNullOrEmpty(dom))
                    _domainId = dom;

                // 阿里改版后 default_drive_id 指向「备份盘」，用户「全部文件」在「资源盘」。
                string rid = PanJson.AsString(PanJson.Get(res, "resource_drive_id")) ?? "";
                if (string.IsNullOrEmpty(rid))
                {
                    try
                    {
                        var mig = await PostJsonAsync(
                            AliyunConstants.UserBase + AliyunConstants.DriveMigratePath,
                            new Dictionary<string, object>(), _accessToken, cancel).ConfigureAwait(false);
                        rid = PanJson.AsString(PanJson.Get(mig, "resource_drive_id")) ?? "";
                        string bak = PanJson.AsString(PanJson.Get(mig, "backup_drive_id")) ?? "";
                        if (!string.IsNullOrEmpty(bak))
                            _driveId = bak;
                    }
                    catch (Exception ex)
                    {
                        _driveNote = "资源盘 id 未取到：" + (ex.Message ?? "");
                    }
                }
                if (!string.IsNullOrEmpty(rid))
                    _resourceDriveId = rid;

                // 成功就省掉进网盘时的等待，失败也只记一笔不阻断登录
                // （分享下载不需要设备签名，不该因为签名失败就登不进来）。
                DeviceSessionNote = "";
                try
                {
                    await EnsureDeviceSessionAsync(cancel).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // 资源盘提示更关键，别被设备会话的错误盖掉
                    if (string.IsNullOrEmpty(_driveNote))
                        DeviceSessionNote = ex.Message ?? "";
                }

                _lastError = "";
                LoginState = PanLoginState.Ok(nick);
                return (true, nick);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // 调用方主动取消（切账号/关窗口）—— 不是登录态问题，原样抛给上层。
                throw;
            }
            catch (OperationCanceledException)
            {
                // 不是我们取消的 → HttpClient 超时（.NET Framework 里超时也抛
                _lastError = "校验超时（网络慢或连不上阿里云盘接口），请稍后重试";
                LoginState = PanLoginState.NetworkUnreachable(_lastError);
                return (false, "");
            }
            catch (Exception ex)
            {
                // 不再静默：失败原因留给界面显示（此前 catch {} 吞掉一切，
                // 用户点「验证登录态」只会看到界面毫无反应）。
                _lastError = ex.Message ?? "";
                LoginState = PanLoginClassifier.FromAliyunException(ex);
                return (false, "");
            }
        }

        // ---------------- 设备会话 ----------------

        /// <summary>确保设备会话有效（必要时 create_session 重签）。</summary>
        private async Task EnsureDeviceSessionAsync(CancellationToken cancel)
        {
            if (!string.IsNullOrEmpty(_deviceSignature)
                && DateTime.UtcNow < _deviceSessionExpiresAt.AddSeconds(-60))
                return;

            await EnsureAccessTokenAsync(cancel).ConfigureAwait(false);

            bool identityCreated = false;
            if (string.IsNullOrEmpty(_devicePrivateKey))
            {
                _devicePrivateKey = AliyunSignature.NewPrivateKeyHex();
                identityCreated = true;
            }
            if (string.IsNullOrEmpty(_deviceId))
            {
                _deviceId = NewHexId();
                identityCreated = true;
            }

            // 新生成的设备身份立刻交给宿主落盘：下次启动必须复用同一台设备，
            // 否则每次登录都会在阿里后台新增一台（上限 10 台）。
            var created = DeviceIdentityCreated;
            if (identityCreated && created != null)
            {
                try { created(_deviceId, _devicePrivateKey); }
                catch
                {
                    // 落盘失败只影响下次能否复用设备，不该阻断本次登录。
                }
            }

            // user_id 是签名摘要的一部分，必须先拿到
            if (string.IsNullOrEmpty(_userId))
            {
                var me = await PostJsonAsync(_apiBase + "/v2/user/get",
                    new Dictionary<string, object>(), _accessToken, cancel).ConfigureAwait(false);
                string uid = PanJson.AsString(PanJson.Get(me, "user_id")) ?? "";
                if (string.IsNullOrEmpty(uid))
                    throw new QuarkApiException(
                        "阿里云盘未返回账号标识（user_id），无法建立设备会话，请重新登录。");
                _userId = uid;

                string did = PanJson.AsString(PanJson.Get(me, "default_drive_id")) ?? "";
                if (!string.IsNullOrEmpty(did))
                    _driveId = did;
            }

            AliyunSignatureResult signed;
            try
            {
                signed = AliyunSignature.Sign(_devicePrivateKey, _deviceId, _userId, 0);
            }
            catch (Exception ex)
            {
                throw new QuarkApiException("阿里云盘设备签名失败：" + ex.Message);
            }

            var body = new Dictionary<string, object>
            {
                { "deviceName", AliyunConstants.DeviceName },
                { "modelName", AliyunConstants.DeviceModel },
                { "pubKey", signed.PublicKey },
            };

            // create_session 本身也要带签名头（先用刚算出来的这一份）
            var res = await PostJsonAsync(_apiBase + AliyunConstants.DeviceSessionPath,
                body, _accessToken, cancel, null, _deviceId, signed.Signature).ConfigureAwait(false);

            if (!PanJson.AsBool(PanJson.Get(res, "result")))
            {
                string msg = PanJson.AsString(PanJson.Get(res, "message")) ?? "";
                throw new QuarkApiException("阿里云盘设备会话创建失败"
                    + (string.IsNullOrEmpty(msg) ? "（服务端未返回 result=true）" : "：" + msg)
                    + "。请到官网「登录设备」里清理后重新登录。");
            }

            _deviceSignature = signed.Signature;
            _deviceSessionExpiresAt = DateTime.UtcNow.AddMinutes(AliyunConstants.DeviceSessionMinutes);
        }

        /// <summary>生成 32 位十六进制随机 ID（设备 ID / 请求 ID）。</summary>
        private static string NewHexId()
        {
            var buf = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                rng.GetBytes(buf);
            var sb = new StringBuilder(32);
            for (int i = 0; i < buf.Length; i++)
                sb.Append(buf[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>取分享的 share_token（带提取码）。</summary>
        public async Task<string> GetShareTokenAsync(string shareId, string passcode,
            CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(shareId))
                throw new QuarkApiException("阿里云盘分享 ID 为空。");

            string cached;
            if (_shareTokens.TryGetValue(shareId, out cached) && !string.IsNullOrEmpty(cached))
                return cached;

            var body = new Dictionary<string, object>
            {
                { "share_id", shareId },
                { "share_pwd", passcode ?? "" },
            };

            var res = await PostJsonAsync(_apiBase + "/v2/share_link/get_share_token",
                body, null, cancel).ConfigureAwait(false);

            string token = PanJson.AsString(PanJson.Get(res, "share_token"));
            if (string.IsNullOrEmpty(token))
            {
                string msg = PanJson.AsString(PanJson.Get(res, "message")) ?? "未返回 share_token";
                string code = PanJson.AsString(PanJson.Get(res, "code")) ?? "";
                string hint = null;
                if (code.IndexOf("NotFound.ShareLink", StringComparison.OrdinalIgnoreCase) >= 0)
                    hint = "分享链接已失效、被取消，或 share_id 抄错了。";
                else if (msg.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                         || msg.IndexOf("密码", StringComparison.Ordinal) >= 0)
                    hint = "提取码不正确。";

                throw new QuarkApiException("阿里云盘获取分享凭证失败：" + msg
                    + (string.IsNullOrEmpty(hint) ? "" : "（" + hint + "）"));
            }

            _shareTokens[shareId] = token;
            return token;
        }

        // ---------------- 分享列目录 ----------------

        /// <summary>把上层传来的父目录 ID 归一成阿里云盘认的值。</summary>
        private static string NormalizeShareParent(string parentFid)
        {
            if (string.IsNullOrEmpty(parentFid))
                return "root";
            if (parentFid == "0")
                return "root";
            return parentFid;
        }

        /// <summary>把阿里的报错翻成一句人话。</summary>
        private static string DescribeProbeError(QuarkApiException ex)
        {
            string msg = ex != null && ex.Message != null ? ex.Message : "";
            if (msg.IndexOf("提取码", StringComparison.Ordinal) >= 0
                || msg.IndexOf("密码", StringComparison.Ordinal) >= 0
                || msg.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
                return "提取码不对";
            if (msg.IndexOf("失效", StringComparison.Ordinal) >= 0
                || msg.IndexOf("取消", StringComparison.Ordinal) >= 0
                || msg.IndexOf("不存在", StringComparison.Ordinal) >= 0)
                return "链接已失效";
            return "链接已失效或提取码不对";
        }

        /// <returns>失败返回 (null, null) 或 (null, folderId)，不抛异常 —— 它只是兜底路径。</returns>
        /// <summary>自适应轮询的下一档等待：120 → 240 → 480 → 960 → 1000（封顶）。</summary>
        internal static int NextPollDelayMs(int current)
        {
            if (current <= 0) return 120;
            return current < 1000 ? Math.Min(current * 2, 1000) : 1000;
        }

        /// <summary>走阿里批量网关 /adrive/v4/batch 执行一次文件操作，返回内层响应的 body。</summary>
        private async Task<object> PostBatchAsync(string innerPath, object innerBody,
            string shareToken, CancellationToken cancel)
        {
            var request = new Dictionary<string, object>
            {
                { "id", "0" },
                { "method", "POST" },
                { "url", innerPath },
                { "headers", new Dictionary<string, object> { { "Content-Type", "application/json" } } },
                { "body", innerBody },
            };
            var batchBody = new Dictionary<string, object>
            {
                { "resource", "file" },
                { "requests", new List<object> { request } },
            };

            var batchRes = await PostJsonAsync(_apiBase + AliyunConstants.BatchPath, batchBody,
                _accessToken, cancel, shareToken, _deviceId, _deviceSignature).ConfigureAwait(false);

            var replies = PanJson.AsArray(PanJson.Get(batchRes, "responses"));
            if (replies == null || replies.Length == 0)
                throw new QuarkApiException("阿里批量接口没有返回 responses：" + DescribeError(batchRes));

            var reply = replies[0];
            int status = PanJson.AsInt(PanJson.Get(reply, "status"));
            object body = PanJson.Get(reply, "body");
            if (status < 200 || status >= 300)
            {
                throw new QuarkApiException(string.Format("阿里批量操作失败（HTTP {0}）：{1}",
                    status, DescribeError(body)));
            }

            await WaitAsyncTaskAsync(body, cancel).ConfigureAwait(false);
            return body;
        }

        /// <summary>若响应体带 async_task_id，轮询 /v2/async_task/get 直到 succeed。</summary>
        private async Task WaitAsyncTaskAsync(object body, CancellationToken cancel)
        {
            string taskId = PanJson.AsString(PanJson.Get(body, "async_task_id"));
            if (string.IsNullOrEmpty(taskId))
                return;

            for (int attempt = 0; attempt < 80; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                if (attempt > 0)
                    await Task.Delay(500, cancel).ConfigureAwait(false);

                var res = await PostJsonAsync(_apiBase + AliyunConstants.AsyncTaskGetPath,
                    new Dictionary<string, object> { { "async_task_id", taskId } },
                    _accessToken, cancel, null, _deviceId, _deviceSignature).ConfigureAwait(false);

                string state = (PanJson.AsString(PanJson.Get(res, "state")) ?? "").ToLowerInvariant();
                if (state == "succeed" || state == "success")
                    return;
                if (state == "failed" || state == "fail" || state == "cancelled")
                {
                    throw new QuarkApiException("阿里异步任务失败："
                        + (PanJson.AsString(PanJson.Get(res, "message")) ?? state));
                }
            }
            throw new QuarkApiException("阿里转存任务长时间未完成（异步任务超时）。");
        }

        /// <summary>把服务端错误响应压成一句人话（message / code / 原文兜底）。</summary>
        private static string DescribeError(object res)
        {
            if (res == null) return "无响应";
            string msg = PanJson.AsString(PanJson.Get(res, "message"));
            string code = PanJson.AsString(PanJson.Get(res, "code"));
            if (!string.IsNullOrEmpty(msg) && !string.IsNullOrEmpty(code))
                return msg + "（" + code + "）";
            if (!string.IsNullOrEmpty(msg)) return msg;
            if (!string.IsNullOrEmpty(code)) return code;
            try
            {
                string raw = PanJson.Serialize(res);
                if (raw != null && raw.Length > 300) raw = raw.Substring(0, 300);
                return raw ?? "无响应";
            }
            catch { return "无响应"; }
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
                // 诊断通道坏了不能影响取链
            }
        }

        /// <summary>取自己网盘内文件的直链。</summary>
        /// <summary>从 get_download_url 的响应里取直链。</summary>
        private static string PickDownloadUrl(object res)
        {
            // 2026-12-05（参考 aliyunpan / alist）：PDS 与 OpenAPI 返回的是 `cdn_url`，
            // 老接口只有 `url`/`internal_url`。三个字段都认，避免"有链但当成空"。
            string url = PanJson.AsString(PanJson.Get(res, "cdn_url"));
            if (!string.IsNullOrEmpty(url)) return url;
            url = PanJson.AsString(PanJson.Get(res, "url"));
            if (!string.IsNullOrEmpty(url)) return url;
            return PanJson.AsString(PanJson.Get(res, "internal_url"));
        }

        /// <summary>取自有盘文件的直链，按三代接口依次尝试。</summary>
        private async Task<string> FetchOwnDownloadUrlAsync(string fileId, CancellationToken cancel)
        {
            var body = new Dictionary<string, object>
            {
                { "drive_id", RequireOwnDriveId() },
                { "file_id", fileId },
                { "expire_sec", AliyunConstants.DownloadUrlExpireSec },
            };

            string lastErr = null;

            // ① 老接口（小文件一直可用）
            try
            {
                var res = await PostJsonAsync(_apiBase + AliyunConstants.OwnDownloadUrlPath, body,
                    _accessToken, cancel, null, _deviceId, _deviceSignature).ConfigureAwait(false);
                string url = PickDownloadUrl(res);
                if (!string.IsNullOrEmpty(url)) return url;
                lastErr = DescribeError(res);
            }
            catch (Exception ex) { lastErr = ex.Message; }

            // ② PDS 域名（domain_id 从 user/get 取；拿不到就跳过）
            try
            {
                if (!string.IsNullOrEmpty(_domainId))
                {
                    string pds = "https://" + _domainId + ".api.aliyunpds.com/v2/file/get_download_url";
                    var res = await PostJsonAsync(pds, body, _accessToken, cancel, null,
                        _deviceId, _deviceSignature).ConfigureAwait(false);
                    string url = PickDownloadUrl(res);
                    if (!string.IsNullOrEmpty(url)) return url;
                    lastErr = lastErr ?? DescribeError(res);
                }
            }
            catch (Exception ex) { lastErr = lastErr ?? ex.Message; }

            // ③ OpenAPI（需要 openapi 权限的 token；拿不到时不影响前两条的结果）
            try
            {
                var res = await PostJsonAsync(_apiBase + "/adrive/v1.0/openFile/getDownloadUrl", body,
                    _accessToken, cancel, null, _deviceId, _deviceSignature).ConfigureAwait(false);
                string url = PickDownloadUrl(res);
                if (!string.IsNullOrEmpty(url)) return url;
                lastErr = lastErr ?? DescribeError(res);
            }
            catch (Exception ex) { lastErr = lastErr ?? ex.Message; }

            _lastSaveError = "阿里三种取链接口都没返回直链"
                + "（老接口/阿里 PDS/OpenAPI 均失败；文件 file_id " + fileId
                + "）：" + (lastErr ?? "空响应");
            return null;
        }

        public async Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default)
        {
            if (files == null || files.Count == 0)
                return new List<DownloadLink>();

            PanLoginGuard.RequireLogin(PanKind.Aliyun, HasLoginCredential, "获取自有文件直链");
            await EnsureAccessTokenAsync(cancel).ConfigureAwait(false);

            // 2026-12-04：串行 → 有限并发（4 路），并让每个文件独立成败。
            // 阿里只能一个 file_id 一发（没有批量取直链的接口），见 LinkFetchFanout 的说明。
            string lastErr = null;
            var links = await LinkFetchFanout.RunAsync(files,
                async f =>
                {
                    string url = await FetchOwnDownloadUrlAsync(f.Fid, cancel).ConfigureAwait(false);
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
                    // 只留第一条：失败原因通常完全相同（风控/过期），全拼上去界面放不下
                    if (lastErr == null)
                        lastErr = string.Format("「{0}」取直链失败：{1}", f.Name, ex.Message);
                },
                cancel).ConfigureAwait(false);

            // 部分失败必须留痕：原来串行版是静默 continue，用户看到「只下了一半」却不知道为什么。
            if (links.Count < files.Count && lastErr != null)
                Report("[取链] 阿里 " + (files.Count - links.Count) + "/" + files.Count + " 个文件没拿到直链：" + lastErr);
            return links;
        }

        // ---------------- HTTP ----------------

        /// <summary>POST JSON 到阿里接口，失败抛 。</summary>
        private async Task<object> PostJsonAsync(string url, object body, string accessToken,
            CancellationToken cancel, string shareToken = null,
            string deviceId = null, string signature = null,
            bool allowTokenRefresh = true)
        {
            const int maxAttempts = 4;
            string payload = PanJson.Serialize(body);
            // 401 后最多换一次令牌再重试，避免反复换导致死循环（refresh_token 单次有效，换多了更糟）。
            bool refreshedOnce = false;

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

                    req.Headers.TryAddWithoutValidation("User-Agent", AliyunConstants.ApiUa);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                    req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
                    req.Headers.TryAddWithoutValidation("Referer", AliyunConstants.Referer);
                    req.Headers.TryAddWithoutValidation("Origin", AliyunConstants.Origin);
                    req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                    req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
                    req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
                    req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-site");

                    if (!string.IsNullOrEmpty(accessToken))
                        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
                    if (!string.IsNullOrEmpty(shareToken))
                        req.Headers.TryAddWithoutValidation(AliyunConstants.ShareTokenHeader, shareToken);

                    // 设备签名头：阿里新版按它校验「网页版客户端 + 已登记设备」。
                    // 缺了它，列目录/容量接口会直接回 DeviceSessionSignatureInvalid。
                    if (!string.IsNullOrEmpty(deviceId))
                    {
                        req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
                        req.Headers.TryAddWithoutValidation("X-Canary", AliyunConstants.Canary);
                        req.Headers.TryAddWithoutValidation("X-Request-Id", NewHexId());
                    if (!string.IsNullOrEmpty(signature))
                        req.Headers.TryAddWithoutValidation("X-Signature", signature);
                }

                    using (var resp = await _http.SendAsync(req, cancel).ConfigureAwait(false))
                    {
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                        if (!resp.IsSuccessStatusCode)
                        {
                            // 把服务端的 code/message 抽出来，别把整段 JSON 糊到用户脸上
                            var err = PanJson.Deserialize(text);
                            string emsg = PanJson.AsString(PanJson.Get(err, "message"));
                            string ecode = PanJson.AsString(PanJson.Get(err, "code")) ?? "";

                            // 🚨 401（以及明确说令牌有问题的 403）：服务端已经判本地令牌失效。
                            // 我们最长会拿着死令牌硬撞到推算的过期时间（近 2 小时），期间所有操作全失败。
                            bool tokenRejected = (int)resp.StatusCode == 401
                                || ((int)resp.StatusCode == 403
                                    && ecode.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0);
                            if (tokenRejected && !refreshedOnce && allowTokenRefresh
                                && !string.IsNullOrEmpty(accessToken))
                            {
                                refreshedOnce = true;
                                _accessToken = null;
                                _accessTokenExpiresAt = DateTime.MinValue;
                                try
                                {
                                    await EnsureAccessTokenAsync(cancel).ConfigureAwait(false);
                                    accessToken = _accessToken;
                                    continue;
                                }
                                catch (QuarkApiException)
                                {
                                    // 换不到就按下面的原始错误报出去，别再重试
                                }
                            }

                            // 限流 / 服务端临时故障 → 退避重试，不要立刻判死刑
                            bool retriable = (int)resp.StatusCode == 429
                                             || (int)resp.StatusCode >= 500
                                             || ecode.IndexOf("BlockException", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (retriable && attempt < maxAttempts)
                            {
                                await Task.Delay(1000 * (1 << (attempt - 1)), cancel).ConfigureAwait(false);
                                continue;
                            }

                            // 把 HTTP 状态与业务码一并带上：上层要据此区分
                            if (retriable)
                            {
                                throw new QuarkApiException(string.Format(
                                    "阿里云盘限流（{0}）：{1}。稍等一会儿再试，或减少同时进行的操作。",
                                    ecode, string.IsNullOrEmpty(emsg) ? "请求过于频繁" : emsg),
                                    ecode, null, (int)resp.StatusCode);
                            }

                            if (!string.IsNullOrEmpty(emsg))
                            {
                                throw new QuarkApiException(string.Format(
                                    "阿里云盘返回错误（{0}）：{1}", ecode, emsg),
                                    ecode, null, (int)resp.StatusCode);
                            }
                            throw new QuarkApiException(string.Format(
                                "阿里云盘接口返回 HTTP {0}：{1}",
                                (int)resp.StatusCode, Truncate(text, 200)),
                                ecode, null, (int)resp.StatusCode);
                        }

                        var obj = PanJson.Deserialize(text);
                        if (obj == null)
                            throw new QuarkApiException("阿里云盘接口返回无法解析：" + Truncate(text, 200));
                        return obj;
                    }
                }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (QuarkApiException)
                {
                    throw;
                }
                catch (Exception ex) when (GeZi.Core.Support.RetryPolicy.IsTransportIo(ex))
                {
                    // 连接层抖动（DNS、连接被重置、TLS 失败）直接抛给用户 ——
                    if (attempt >= maxAttempts)
                        throw;

                    Report(string.Format("阿里接口网络异常（{0}），第 {1}/{2} 次失败，退避后重试",
                        ex.GetType().Name, attempt, maxAttempts));
                    await GeZi.Core.Support.RetryPolicy.BackoffAsync(attempt, cancel).ConfigureAwait(false);
                }
            }
        }

        internal static PanFileEntry NormalizeEntry(object it)
        {
            var d = PanJson.AsDict(it);
            if (d == null)
                return new PanFileEntry { Fid = "", Name = "", Size = 0 };

            string type = PanJson.AsString(PanJson.Get(d, "type")) ?? "";
            return new PanFileEntry
            {
                Fid = PanJson.AsString(PanJson.Get(d, "file_id")) ?? "",
                Name = PanJson.AsString(PanJson.Get(d, "name")) ?? "",
                Size = PanJson.AsLong(PanJson.Get(d, "size")),
                IsDir = string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase),
                Token = PanJson.AsString(PanJson.Get(d, "file_id")) ?? "",
                // 阿里的 content_hash 通常是 sha1，这里按 sha1 存；下载完成后按它校验
                Sha1 = PanJson.AsString(PanJson.Get(d, "content_hash")),
                ModifiedAtUtc = PanTime.FromIso(PanJson.Get(d, "updated_at")),
            };
        }

        /// <summary>自有网盘列表条目归一化（Items 与分享 Items 字段一致，Token 留空）。</summary>
        internal static QuarkFileEntry NormalizeOwnEntry(object it)
        {
            string type = PanJson.AsString(PanJson.Get(it, "type")) ?? "";
            return new QuarkFileEntry
            {
                Fid = PanJson.AsString(PanJson.Get(it, "file_id")) ?? "",
                Name = PanJson.AsString(PanJson.Get(it, "name")) ?? "",
                Size = PanJson.AsLong(PanJson.Get(it, "size")),
                IsDir = string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase),
                // 自有文件不需要 share_fid_token；留空让下载器走 GetOwnDownloadLinksAsync
                Token = "",
                ModifiedAtUtc = PanTime.FromIso(PanJson.Get(it, "updated_at")),
            };
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }
    }
}

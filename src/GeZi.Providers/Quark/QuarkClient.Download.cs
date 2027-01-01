// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// QuarkClient partial（拆分自 QuarkClient.cs）：直链获取、缓存评分与 Cookie 保活

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Core.Api;
using GeZi.Providers.Uc;
using GeZi.Providers.Shared;

namespace GeZi.Providers.Quark
{
    public partial class QuarkClient : IDisposable
{
        // ---------------- 底层请求 ----------------

        private Timer _keepAliveTimer;

        private readonly object _keepAliveLock = new object();

        /// <summary>上次尝试续期 __puus 的时刻（UTC），用于按 90 分钟节流。</summary>
        private DateTime _lastPuusRefreshAt = DateTime.MinValue;

        /// <summary>续期互斥闸门：同一时刻只允许一个 /1/clouddrive/config 在飞。</summary>
        private readonly SemaphoreSlim _puusRefreshGate = new SemaphoreSlim(1, 1);

        /// <summary>最近一次续期是否成功。等闸门的调用方直接复用它，不再单独发请求。</summary>
        private volatile bool _lastPuusRefreshOk;

        /// <summary>连续鉴权失败（401/412）计数：用于让 401 退避时间逐次拉长，避免把风控撞得更紧。</summary>
        private int _authStrike;

        /// <summary>取我的网盘直链。 策略：把所有官方入口都问一遍（而不是"第一个能用就用"）， 再把候选用 打分，挑质量最好的一组返回。</summary>
        /// <summary>取我的网盘直链。</summary>
        /// <param name="fids">文件 fid。</param>
        /// <param name="collectAll">true = 把所有入口的结果合并返回（按 host 去重），用于「多 CDN 节点分摊」。</param>
        public async Task<List<DownloadLink>> GetDownloadAsync(IList<string> fids, bool collectAll = false,
            CancellationToken cancel = default(CancellationToken))
        {
            // T19：未登录/游客直接挡掉 —— 发一个注定失败的请求只会得到 401，
            // 上层还得从 401 反推「其实没登录」，不如在这里就说清楚。
            RequireLogin("获取自有文件直链");
            if (collectAll) return await GetDownloadCollectAllAsync(fids, cancel).ConfigureAwait(false);

            var attempts = new[]
            {
                // 入口 1：PC 客户端入口（常规最优）
                DownloadQuery("uc_param_str", ""),
                // 入口 2：网页端入口（CDN 选择策略可能不同）
                DownloadQuery("uc_param_str", "", "entry", "ft"),
                // 入口 3：移动端入口（部分网络下反而更稳）
                DownloadQuery("uc_param_str", "", "fr", "android"),
            };

            object lastRes = null;
            string lastErr = null;
            List<DownloadLink> best = null;

            for (int ai = 0; ai < attempts.Length; ai++)
            {
                var q = attempts[ai];
                try
                {
                    var res = await RequestAsync(HttpMethod.Post,
                        _apiBase + "/1/clouddrive/file/download", q,
                        new { fids = fids }, 30, cancel).ConfigureAwait(false);
                    Check(res, "获取直链");
                    var list = ParseDownloadData(Get(AsDict(res), "data"));
                    if (IsUsable(list))
                    {
                        lastRes = res;   // 留作兜底
                        if (best == null || TotalScore(list) > TotalScore(best))
                            best = list;

                        // （collectAll 时不能提前收工，否则拿不到其他域名的候选）
                        // 现在只要有一条链剩余有效期不足 10 分钟，就必须再问入口 2/3 拿更耐用的。
                        if (!collectAll && ai == 0 && AvgScore(list) >= FastPathScore && FreshEnough(list))
                            return list;
                    }
                    else
                    {
                        lastRes = res;
                    }
                }
                catch (QuarkApiException ex)
                {
                    lastErr = ex.Message;
                    // 登录态/风控类错误：换入口（entry/ft/android）也是同样结果，停手不再连撞。
                    if (IsAuthFailure(ex)) break;
                }
            }

            if (best != null)
                return best;
            if (lastRes != null)
                return ParseDownloadData(Get(AsDict(lastRes), "data"));
            throw new QuarkApiException(lastErr ?? "获取直链失败");
        }

        public async Task<List<DownloadLink>> GetDownloadCollectAllAsync(IList<string> fids,
            CancellationToken cancel = default(CancellationToken))
        {
            var all = new List<DownloadLink>();
            var seenHost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var attempts = new[]
            {
                DownloadQuery("uc_param_str", ""),
                DownloadQuery("uc_param_str", "", "entry", "ft"),
                DownloadQuery("uc_param_str", "", "fr", "android"),
            };
            object lastRes = null;
            string lastErr = null;
            foreach (var q in attempts)
            {
                try
                {
                    var res = await RequestAsync(HttpMethod.Post,
                        _apiBase + "/1/clouddrive/file/download", q,
                        new { fids = fids }, 30, cancel).ConfigureAwait(false);
                    Check(res, "获取直链");
                    lastRes = res;
                    var list = ParseDownloadData(Get(AsDict(res), "data"));
                    if (list == null) continue;
                    foreach (var l in list)
                    {
                        if (string.IsNullOrEmpty(l.DownloadUrl)) continue;
                        string host;
                        try { host = new Uri(l.DownloadUrl).Host; } catch { continue; }
                        if (!seenHost.Add(host)) continue;   // 同域名只留第一个
                        all.Add(l);
                    }
                }
                catch (QuarkApiException ex) { lastErr = ex.Message; if (IsAuthFailure(ex)) break; }
            }
            if (all.Count > 0) return all;
            if (lastRes != null) return ParseDownloadData(Get(AsDict(lastRes), "data"));
            throw new QuarkApiException(lastErr ?? "获取直链失败");
        }

        public async Task<List<DownloadLink>> GetShareDownloadAsync(IList<string> fids, IList<string> tokens,
            string pwdId, string stoken, CancellationToken cancel = default(CancellationToken))
        {
            var attempts = new[]
            {
                DownloadQuery("entry", "ft"),
                DownloadQuery("uc_param_str", ""),
                DownloadQuery("uc_param_str", "", "fr", "android"),
            };

            object lastRes = null;
            string lastErr = null;
            List<DownloadLink> best = null;

            for (int ai = 0; ai < attempts.Length; ai++)
            {
                var q = attempts[ai];
                try
                {
                    var res = await RequestAsync(HttpMethod.Post,
                        _apiBase + "/1/clouddrive/file/download", q,
                        new { fids = fids, fids_token = tokens, pwd_id = pwdId, stoken = stoken },
                        cancel: cancel).ConfigureAwait(false);
                    Check(res, "获取分享直链");
                    var list = ParseDownloadData(Get(AsDict(res), "data"));
                    if (IsUsable(list))
                    {
                        lastRes = res;
                        if (best == null || TotalScore(list) > TotalScore(best))
                            best = list;

                        // 快速路径：入口 1 质量已达标就收工，不再问其余入口
                        // 2026-12-04（T70）：同上，快过期的链不许触发收工。
                        if (ai == 0 && AvgScore(list) >= FastPathScore && FreshEnough(list))
                            return list;
                    }
                    else
                    {
                        lastRes = res;
                    }
                }
                catch (QuarkApiException ex)
                {
                    lastErr = ex.Message;
                    // 登录态/风控类错误：换入口（entry/ft/android）也是同样结果，停手不再连撞。
                    if (IsAuthFailure(ex)) break;
                }
            }

            if (best != null)
                return best;
            if (lastRes != null)
                return ParseDownloadData(Get(AsDict(lastRes), "data"));
            throw new QuarkApiException(lastErr ?? "获取分享直链失败");
        }

        /// <summary>入口 1 快速路径的质量门槛：平均分达到它就采用，不再问其余入口。</summary>
        private const int FastPathScore = 130;

        /// <summary>一组直链的平均质量分，用于判断是否已达标（总分在多文件时不可比）。</summary>
        private static double AvgScore(List<DownloadLink> list)
        {
            if (list == null || list.Count == 0)
                return -1;
            return (double)TotalScore(list) / list.Count;
        }

        /// <summary>一组直链的总质量分（各条之和），用于在多个入口结果间择优。</summary>
        private static long TotalScore(List<DownloadLink> list)
        {
            long sum = 0;
            if (list == null)
                return sum;
            foreach (var l in list)
            {
                int s = LinkQuality.Score(l?.DownloadUrl);
                sum += s < 0 ? 0 : s;
            }
            return sum;
        }

        /// <summary>整组直链的有效期是否都够用。</summary>
        private static bool FreshEnough(List<DownloadLink> list)
        {
            if (list == null || list.Count == 0)
                return false;
            foreach (var l in list)
            {
                if (!LinkQuality.HasAdequateLifetime(l != null ? l.DownloadUrl : null))
                    return false;
            }
            return true;
        }

        /// <summary>判断一批直链结果是否"可用"：至少有一条带非空 URL 且长度合理。</summary>
        private static bool IsUsable(List<DownloadLink> list)
        {
            if (list == null || list.Count == 0)
                return false;
            foreach (var l in list)
            {
                if (!string.IsNullOrEmpty(l.DownloadUrl) && l.DownloadUrl.Length > 20)
                    return true;
            }
            return false;
        }

        private static List<DownloadLink> ParseDownloadData(object data)
        {
            var result = new List<DownloadLink>();
            var arr = AsArray(data);
            if (arr != null)
            {
                foreach (var it in arr)
                    result.Add(NormalizeDownload(it));
            }
            else
            {
                var d = AsDict(data);
                if (d != null)
                {
                    var list = AsArray(Get(d, "list"));
                    if (list != null)
                    {
                        foreach (var it in list)
                            result.Add(NormalizeDownload(it));
                    }
                    else
                    {
                        var files = AsArray(Get(d, "files"));
                        if (files != null)
                            foreach (var it in files)
                                result.Add(NormalizeDownload(it));
                        else
                            result.Add(NormalizeDownload(d));
                    }
                }
            }
            return result;
        }

        // ---------------- 会话保活 ----------------

        /// <summary>登录态保活：低频访问一个轻量接口，让服务端保持会话活跃， 避免长时间闲置后 Cookie 被回收导致下次操作直接失败。</summary>
        public async Task<bool> KeepAliveAsync()
        {
            try
            {
                await ListDirAsync("0", 1).ConfigureAwait(false);
                // 失败不影响保活结论（真失效会在下一轮请求里暴露）。
                if (DateTime.UtcNow - _lastPuusRefreshAt
                    > TimeSpan.FromMilliseconds(UcConstants.PuusRefreshIntervalMs))
                {
                    await RefreshPuusAsync().ConfigureAwait(false);
                }
                LoginState = PanLoginState.Ok(_accountSig ?? "");
                return true;
            }
            catch (Exception ex)
            {
                // 心跳失败必须分清"服务端说凭据无效"和"网络/风控没打通"：
                // 后者判成过期会让用户白扫一次码（历史上就是这样）。
                LoginState = PanLoginClassifier.FromQuarkException(ex);
                return false;
            }
        }

        /// <summary>快速校验 __puus 是否仍然有效（轻量、短超时）。</summary>
        private async Task<bool> QuickValidateAsync()
        {
            try
            {
                await RequestCoreAsync(HttpMethod.Get, _accountUrl,
                    new Dictionary<string, string> { { "fr", "pc" }, { "platform", "pc" } },
                    null, 10).ConfigureAwait(false);
                return true;
            }
            catch (QuarkApiException ex) when (ex.HttpStatus == 401 || ex.HttpStatus == 412)
            {
                return false;
            }
            catch
            {
                // 网络波动时再用 ListDir 做一次交叉验证，不轻易误判失效
                try
                {
                    await RequestCoreAsync(HttpMethod.Get,
                        _apiBase + "/1/clouddrive/file/sort",
                        new Dictionary<string, string>
                        {
                            { "pr", _pr }, { "fr", "pc" },
                            { "pdir_fid", "0" }, { "_page", "1" }, { "_size", "1" },
                        }, null, 10).ConfigureAwait(false);
                    return true;
                }
                catch (QuarkApiException ex2) when (ex2.HttpStatus == 401 || ex2.HttpStatus == 412)
                {
                    return false;
                }
                catch
                {
                    // 两次都因网络失败，保守视为仍有效，避免网络抖动误杀
                    return true;
                }
            }
        }

        /// <summary>刷新 __puus（会话级短命凭证），**不要求用户重新登录**。</summary>
        /// <returns>成功刷新并写回会话返回 true。</returns>
        public async Task<bool> RefreshPuusAsync()
        {
            // 🚨 2026-10-28 补刷新闸门。
            if (!await _puusRefreshGate.WaitAsync(0).ConfigureAwait(false))
            {
                await _puusRefreshGate.WaitAsync().ConfigureAwait(false);
                bool reused = _lastPuusRefreshOk;
                _puusRefreshGate.Release();
                return reused;
            }

            try
            {
                bool ok = await RefreshPuusCoreAsync().ConfigureAwait(false);
                _lastPuusRefreshOk = ok;
                return ok;
            }
            finally
            {
                _puusRefreshGate.Release();
            }
        }

        /// <summary>的实际实现（不含互斥，调用方必须已持有闸门）。</summary>
        private async Task<bool> RefreshPuusCoreAsync()
        {
            // 无论成败都记一次时间：失败时不要把保活心跳变成"每次都要重试刷新"
            _lastPuusRefreshAt = DateTime.UtcNow;

            string current = CookieStr;
            if (string.IsNullOrEmpty(current))
                return false;

            // 没有 __pus 就没有长效凭证，刷新必然失败（YunX 的 isValidCookie 同样要求它）
            var parsed = QuarkSession.ParseCookies(current);
            string pus;
            if (!parsed.TryGetValue(UcConstants.CookiePus, out pus) || string.IsNullOrEmpty(pus))
                return false;

            // 摘掉 __puus 才是刷新；带着旧值去问，服务端不会重新签发
            string stripped = StripCookie(current, UcConstants.CookiePuus);
            if (string.IsNullOrEmpty(stripped))
                return false;

            string configUrl = _kind == PanKind.Uc ? UcConstants.ConfigUrl : QuarkConstants.ConfigUrl;

            // UC 的 config 也在 pc-api.uc.cn 上，同样被 TLS 指纹拦，必须走 OpenSSL 通道。
            // 这里不能用临时 QuarkSession（那条路是原生 HttpClient），要直接拿 stripped 拼头。
            if (NeedsOpenSsl(configUrl))
            {
                try
                {
                    var uri = new Uri(configUrl);
                    var hdrs = _session.BuildHeadersForKind(configUrl, api: true);
                    // 换成摘掉 __puus 的 Cookie 串，服务端才会重新签发
                    hdrs["Cookie"] = stripped;
                    var resp = await Task.Run(() => OpenSslTls.Send(
                        uri.Host, "GET", uri.PathAndQuery, hdrs, null, 20000)).ConfigureAwait(false);

                    string fresh = null;
                    foreach (var c in resp.Cookies)
                    {
                        if (string.IsNullOrEmpty(c.Key) || string.IsNullOrEmpty(c.Value))
                            continue;
                        if (string.Equals(c.Key, UcConstants.CookiePuus, StringComparison.OrdinalIgnoreCase))
                            fresh = c.Value;
                        else if (string.Equals(c.Key, UcConstants.CookiePus, StringComparison.OrdinalIgnoreCase))
                            _session.SetCookie(UcConstants.CookiePus, c.Value);
                    }
                    if (string.IsNullOrEmpty(fresh))
                        return false;
                    _session.SetCookie(UcConstants.CookiePuus, fresh);
                    RaiseCookieChanged(current);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            QuarkSession tmp = null;
            try
            {
                tmp = new QuarkSession(stripped, DecompressionMethods.None, _kind);
                tmp.MinIntervalMs = 0;      // 刷新是一次性请求，不必节流
                using (var resp = await tmp.SendWithRetryAsync(() =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, configUrl);
                    tmp.ApplyHeadersForKind(req, configUrl, api: true);
                    return req;
                }, 2, CancellationToken.None).ConfigureAwait(false))
                {
                    // 服务端下发的 __puus/__pus 由临时会话的 CookieContainer 自动收下
                    string newPuus = tmp.GetCookieValue(UcConstants.CookiePuus);
                    if (string.IsNullOrEmpty(newPuus))
                        return false;

                    _session.SetCookie(UcConstants.CookiePuus, newPuus);
                    string newPus = tmp.GetCookieValue(UcConstants.CookiePus);
                    if (!string.IsNullOrEmpty(newPus) && !string.Equals(newPus, pus, StringComparison.Ordinal))
                        _session.SetCookie(UcConstants.CookiePus, newPus);
                    RaiseCookieChanged(current);
                    return true;
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (tmp != null)
                    tmp.Dispose();
            }
        }

        /// <summary>通知订阅方「会话 Cookie 变了」。</summary>
        private void RaiseCookieChanged(string oldCookie)
        {
            try { CookieChanged?.Invoke(); } catch { /* 续期已成功、新 Cookie 已在内存；订阅方的落盘异常不能反过来炸掉续期流程（落盘失败应在订阅方留痕）。 */ }
            try
            {
                var sink = CookieRotatedSink;
                if (sink != null)
                    sink(Kind, oldCookie ?? "", CookieStr ?? "");
            }
            catch
            {
                // 宿主落盘失败不影响已续期的会话
            }
        }

        /// <summary>从 Cookie 串里去掉指定名字的项（对应 YunX 的 withoutPuus）。</summary>
        private static string StripCookie(string cookie, string name)
        {
            if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(name))
                return cookie;
            var parts = new List<string>();
            foreach (var raw in cookie.Split(';'))
            {
                string p = raw.Trim();
                if (p.Length == 0)
                    continue;
                if (p.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                    continue;
                parts.Add(p);
            }
            return string.Join("; ", parts);
        }

        /// <summary>启动后台保活心跳。周期带随机抖动，避免固定节奏被识别。</summary>
        public void StartKeepAlive(int intervalMinutes = 5)
        {
            lock (_keepAliveLock)
            {
                _keepAliveFails = 0;      // 重新开始保活 → 失败计数归零
                StopKeepAliveLocked();
                // 首次触发：interval 的 50%–100% 随机（避免所有实例同时心跳）
                int dueMs = (int)(intervalMinutes * 60 * 1000 * (0.5 + 0.5 * Rng.NextDouble()));
                int periodMs = intervalMinutes * 60 * 1000;
                _keepAliveTimer = new Timer(_ => { var __ = KeepAliveTickAsync(); },
                    null, dueMs, periodMs);
            }
        }

        /// <summary>停止后台保活心跳。</summary>
        public void StopKeepAlive()
        {
            lock (_keepAliveLock)
            {
                _keepAliveFails = 0;      // 重新开始保活 → 失败计数归零
                StopKeepAliveLocked();
            }
        }

        private void StopKeepAliveLocked()
        {
            _keepAliveTimer?.Dispose();
            _keepAliveTimer = null;
        }

        /// <summary>保活心跳**连续失败**到阈值时触发一次 —— 登录态很可能已经失效。</summary>
        public event Action LoginExpired;

        /// <summary>会话 Cookie 被自动续期后触发（__puus 刷新、__pus 轮换）。</summary>
        public event Action CookieChanged;

        /// <summary>2026-12-31：全局 Cookie 轮换出口（旧 Cookie, 新 Cookie）——宿主据此写回「本次请求所用 Cookie 所属的那一行」。</summary>
        public static Action<PanKind, string, string> CookieRotatedSink;

        /// <summary>连续失败几次才判定登录失效。</summary>
        private const int KeepAliveFailThreshold = 2;

        private int _keepAliveFails;

        private async Task KeepAliveTickAsync()
        {
            try
            {
                bool ok = await KeepAliveAsync().ConfigureAwait(false);
                if (ok)
                {
                    _keepAliveFails = 0;
                    return;
                }

                // ⚠️ 单次失败不算数：网络抖一下也会失败。连续 2 次才判定失效
                // （与 ValidateAsync 里"两次都因网络失败保守视为仍有效"同一个思路）。
                if (!LoginState.NeedsRelogin)
                {
                    _keepAliveFails = 0;
                    return;
                }

                _keepAliveFails++;
                if (_keepAliveFails >= KeepAliveFailThreshold)
                {
                    StopKeepAlive();      // 已经失效了就别再打了
                    try { LoginExpired?.Invoke(); } catch { /* LoginExpired 订阅方在后台线程执行；提示发不出去也不能中断「已判定失效、停掉心跳」的收尾。 */ }
                }
            }
            catch { /* 保活是后台定时器：失败已由 KeepAliveAsync 分类进 LoginState，这里兜最后一道，不能让回调异常终止后续心跳。 */ }
        }
    }
}

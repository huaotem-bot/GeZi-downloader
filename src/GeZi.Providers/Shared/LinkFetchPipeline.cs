// GeZi —— 多网盘下载器 (WPF/net48)

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;

namespace GeZi.Providers.Shared
{
    /// <summary>一条「为什么没取到直链」的原因，按发生阶段区分。</summary>
    public enum LinkFetchFailureStage
    {
        /// <summary>批量接口整体抛异常（限流 / 风控 / 接口改版）。</summary>
        BatchError,

        /// <summary>批量接口成功，但返回里没有这个文件的 download_url。</summary>
        BatchMissingUrl,

        /// <summary>逐个单请求也没返回 download_url。</summary>
        SingleMissingUrl,

        /// <summary>逐个单请求抛异常。</summary>
        SingleError,
    }

    /// <summary>一条失败原因（阶段 + 原始消息），文案由 统一给。</summary>
    public sealed class LinkFetchFailure
    {
        public LinkFetchFailureStage Stage { get; set; }

        /// <summary>异常消息等附加信息； 等无附加信息时为 null。</summary>
        public string Detail { get; set; }

        /// <summary>给用户看的一句话。文案与搬进管线前逐字一致（用户靠它判断是额度还是风控）。</summary>
        public string Describe()
        {
            switch (Stage)
            {
                case LinkFetchFailureStage.BatchError:
                    return "接口报错: " + (Detail ?? "");
                case LinkFetchFailureStage.BatchMissingUrl:
                    return "接口未返回该文件的 download_url";
                case LinkFetchFailureStage.SingleMissingUrl:
                    return "单个请求仍未返回 download_url";
                case LinkFetchFailureStage.SingleError:
                    return "单个请求报错: " + (Detail ?? "");
                default:
                    return "未知";
            }
        }
    }

    /// <summary>取链管线的结果。</summary>
    public sealed class LinkFetchOutcome
    {
        /// <summary>fid → 完整取链结果（含 download_url 与内容哈希）。</summary>
        public Dictionary<string, DownloadLink> Links { get; } = new Dictionary<string, DownloadLink>();

        /// <summary>最终仍然没取到链的目标（保持输入顺序）。</summary>
        public List<LinkTarget> Missing { get; } = new List<LinkTarget>();

        /// <summary>fid → 失败原因（只对 里的项有值）。</summary>
        public Dictionary<string, LinkFetchFailure> Failures { get; } =
            new Dictionary<string, LinkFetchFailure>();

        /// <summary>命中直链缓存、没有发请求的条数。</summary>
        public int Cached { get; set; }

        /// <summary>本次取链是否遇到过限流/鉴权拒绝（401/412/429 等）。</summary>
        public bool Throttled { get; set; }

        /// <summary>是否因连续限流而提前熔断（剩余文件未再请求）。</summary>
        public bool BreakByThrottle { get; set; }
    }

    /// <summary>管线参数。默认值与搬进管线前的硬编码值逐个一致。</summary>
    public sealed class LinkFetchOptions
    {
        public static readonly LinkFetchOptions Default = new LinkFetchOptions();

        /// <summary>每轮重试前的等待；数组长度 = 轮数。</summary>
        public int[] DelaysMs { get; set; } = { 0, 800, 1600, 3000, 5000 };

        /// <summary>单次批量请求包含的文件数。</summary>
        public int BatchSize { get; set; } = 20;

        /// <summary>同时进行的批次数（真正限流靠 QuarkSession 的令牌桶，这里只是叠网络往返）。</summary>
        public int BatchConcurrency { get; set; } = 4;

        /// <summary>剩多少条以内才值得逐个单请求兜底。</summary>
        public int SingleRetryMax { get; set; } = 30;

        /// <summary>逐个单请求之间的间隔。</summary>
        public int SingleRetryDelayMs { get; set; } = 150;

        /// <summary>连续多少轮「整轮被限流/鉴权拒绝」后熔断，不再重试；0 或负数 = 不熔断。</summary>
        public int ThrottleBreakRounds { get; set; } = 2;

        /// <summary>触发限流后的首次降温等待（毫秒），连续触发按 2 倍递增（上限 4 倍）。</summary>
        public int ThrottleCooldownMs { get; set; } = 3000;

        /// <summary>本轮出现过限流后，逐个单请求兜底最多再试几个：0 = 直接跳过逐个兜底，负数 = 沿用 SingleRetryMax。</summary>
        public int ThrottleSingleRetryMax { get; set; } = 0;

        /// <summary>逐个兜底阶段连续多少次限流后中止（0 = 不中止）。</summary>
        public int ThrottleSingleBreak { get; set; } = 2;
    }

    /// <summary>「一批文件取直链」的通用编排：**缓存 → 多轮批量重试 → 逐个单请求兜底 → 逐条归因**。</summary>
    public static class LinkFetchPipeline
    {
        /// <summary>取一批文件的直链。</summary>
        /// <param name="targets">待取链目标（顺序会被保留到 ）。</param>
        /// <param name="cacheGet">读直链缓存；返回 null = 未命中。</param>
        /// <param name="cachePut">写回直链缓存（成功的链与哈希都要写）。</param>
        /// <param name="fetchBatch">取一批的原始实现；抛异常表示这一批整体失败。</param>
        /// <param name="logDetail">写 [详细] 日志（排障主入口）。</param>
        /// <param name="log">写普通日志（用户在界面上能看到的通知）。</param>
        public static async Task<LinkFetchOutcome> FetchAsync(
            IList<LinkTarget> targets,
            Func<string, DownloadLink> cacheGet,
            Action<DownloadLink> cachePut,
            Func<IList<LinkTarget>, Task<List<DownloadLink>>> fetchBatch,
            Action<string> logDetail,
            Action<string> log,
            CancellationToken ct = default(CancellationToken),
            LinkFetchOptions options = null)
        {
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (cacheGet == null) throw new ArgumentNullException(nameof(cacheGet));
            if (cachePut == null) throw new ArgumentNullException(nameof(cachePut));
            if (fetchBatch == null) throw new ArgumentNullException(nameof(fetchBatch));

            var opt = options ?? LinkFetchOptions.Default;
            ct.ThrowIfCancellationRequested();

            var outcome = new LinkFetchOutcome();
            var urls = outcome.Links;
            var pending = new List<LinkTarget>(targets);

            // ---- 先查直链缓存（对应 Python 的 LINK_TTL 复用）----
            // 命中的直接从 pending 里摘掉，不再发请求。
            var miss = new List<LinkTarget>();
            foreach (var t in pending)
            {
                var hit = cacheGet(t.Fid);
                if (hit != null) { urls[t.Fid] = hit; outcome.Cached++; }
                else miss.Add(t);
            }
            if (outcome.Cached > 0)
                logDetail?.Invoke(string.Format("{0} 个文件命中直链缓存（10 分钟内有效），跳过取链。", outcome.Cached));
            pending = miss;

            int[] delays = opt.DelaysMs ?? new int[0];
            int throttleStreak = 0;      // 连续「整轮都撞限流/鉴权拒绝」的轮数
            int nextCooldownMs = 0;      // 下一轮开始前的额外降温等待
            bool throttleBreak = false;  // 熔断：后续轮次与逐个兜底都不再发请求
            for (int round = 0; round < delays.Length && pending.Count > 0; round++)
            {
                ct.ThrowIfCancellationRequested();
                if (round > 0)
                {
                    logDetail?.Invoke(string.Format("{0} 个文件未返回直链，重试第 {1} 轮…", pending.Count, round));
                    await Task.Delay(Math.Max(delays[round], nextCooldownMs), ct);
                    nextCooldownMs = 0;
                }
                var next = new List<LinkTarget>();
                int roundThrottle = 0, roundOtherErr = 0, roundOk = 0;

                // 注意：真正限制请求频率的是 QuarkSession 的令牌桶，这里的并发不会提高对服务端的请求频率。
                var batches = new List<List<LinkTarget>>();
                int batchSize = opt.BatchSize > 0 ? opt.BatchSize : 20;
                for (int i = 0; i < pending.Count; i += batchSize)
                    batches.Add(pending.Skip(i).Take(batchSize).ToList());

                var sync = new object();
                using (var gate = new SemaphoreSlim(opt.BatchConcurrency > 0 ? opt.BatchConcurrency : 1))
                {
                    async Task RunBatchAsync(List<LinkTarget> batch)
                    {
                        await gate.WaitAsync(ct);
                        try
                        {
                            List<DownloadLink> links = null;
                            string err = null;
                            try { links = await fetchBatch(batch); }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { err = ex.Message; }

                            var got = new Dictionary<string, DownloadLink>();
                            if (links != null)
                            {
                                foreach (var l in links)
                                {
                                    if (!string.IsNullOrEmpty(l.Fid) && !string.IsNullOrEmpty(l.DownloadUrl))
                                        got[l.Fid] = l;
                                }
                            }

                            lock (sync)
                            {
                                if (err != null)
                                {
                                    if (IsThrottleError(err)) roundThrottle++;
                                    else roundOtherErr++;
                                    foreach (var t in batch)
                                        outcome.Failures[t.Fid] = new LinkFetchFailure
                                        {
                                            Stage = LinkFetchFailureStage.BatchError,
                                            Detail = err,
                                        };
                                }
                                else roundOk++;
                                foreach (var t in batch)
                                {
                                    DownloadLink link;
                                    if (got.TryGetValue(t.Fid, out link))
                                    {
                                        urls[t.Fid] = link;
                                    }
                                    else
                                    {
                                        if (err == null)
                                            outcome.Failures[t.Fid] = new LinkFetchFailure
                                            {
                                                Stage = LinkFetchFailureStage.BatchMissingUrl,
                                            };
                                        next.Add(t);
                                    }
                                }
                            }
                        }
                        finally { gate.Release(); }
                    }

                    var tasks = new List<Task>(batches.Count);
                    foreach (var b in batches) tasks.Add(RunBatchAsync(b));
                    await Task.WhenAll(tasks);
                }
                pending = next;

                // ---- 401/412/429 熔断 + 降温 ----
                // 整轮批次全部被限流/鉴权拒绝时，继续多轮重试 + 逐个兜底只会把风控撞得更紧。
                if (roundThrottle > 0 && roundOk == 0 && roundOtherErr == 0)
                {
                    outcome.Throttled = true;
                    throttleStreak++;
                    int breakAt = opt.ThrottleBreakRounds;
                    if (breakAt > 0 && throttleStreak >= breakAt)
                    {
                        throttleBreak = true;
                        outcome.BreakByThrottle = true;
                        log?.Invoke(string.Format(
                            "接口连续 {0} 轮返回限流/鉴权拒绝（401/412/429），已中止本次取链：剩余 {1} 个文件未再请求，请冷却 10 分钟以上再试。",
                            throttleStreak, pending.Count));
                        break;
                    }
                    int baseMs = opt.ThrottleCooldownMs > 0 ? opt.ThrottleCooldownMs : 0;
                    if (baseMs > 0)
                    {
                        int mult = 1 << Math.Min(throttleStreak - 1, 2);   // 1x → 2x → 4x
                        nextCooldownMs = baseMs * mult;
                        logDetail?.Invoke(string.Format(
                            "本轮 {0} 个批次被限流/鉴权拒绝（401/412），降温 {1}ms 后再试下一轮…",
                            roundThrottle, nextCooldownMs));
                    }
                }
                else if (roundOk > 0 && throttleStreak > 0)
                {
                    logDetail?.Invoke(string.Format("接口恢复正常，解除限流计数（此前连续 {0} 轮被拒）。", throttleStreak));
                    throttleStreak = 0;
                }
            }

            // 逐个单请求兜底：批量接口更容易被限流，剩少量文件时单独问成功率明显更高。
            // 刚撞过限流时默认跳过（ThrottleSingleRetryMax=0），避免又发几十个单请求继续撞风控。
            int singleMax = opt.SingleRetryMax;
            if (!throttleBreak && pending.Count > 0 && throttleStreak > 0 && singleMax > 0)
            {
                int thrMax = opt.ThrottleSingleRetryMax;
                if (thrMax >= 0 && (thrMax == 0 || pending.Count > thrMax))
                {
                    logDetail?.Invoke(string.Format("刚出现限流（401/412），跳过逐个兜底重试（剩 {0} 个文件）。", pending.Count));
                    singleMax = 0;
                }
                else if (thrMax > 0)
                {
                    singleMax = Math.Min(singleMax, thrMax);
                }
            }
            if (!throttleBreak && pending.Count > 0 && singleMax > 0 && pending.Count <= singleMax)
            {
                logDetail?.Invoke(string.Format("对剩余 {0} 个文件逐个单独重试…", pending.Count));
                var still = new List<LinkTarget>();
                int singleThrottleStreak = 0;
                for (int i = 0; i < pending.Count; i++)
                {
                    var t = pending[i];
                    ct.ThrowIfCancellationRequested();
                    if (opt.SingleRetryDelayMs > 0)
                        await Task.Delay(opt.SingleRetryDelayMs, ct);
                    try
                    {
                        var one = await fetchBatch(new List<LinkTarget> { t });
                        var hit = one == null ? null : one.FirstOrDefault(l => !string.IsNullOrEmpty(l.DownloadUrl));
                        if (hit != null)
                        {
                            urls[t.Fid] = hit;
                            singleThrottleStreak = 0;
                        }
                        else
                        {
                            outcome.Failures[t.Fid] = new LinkFetchFailure
                            {
                                Stage = LinkFetchFailureStage.SingleMissingUrl,
                            };
                            still.Add(t);
                        }
                    }
                    catch (Exception ex)
                    {
                        outcome.Failures[t.Fid] = new LinkFetchFailure
                        {
                            Stage = LinkFetchFailureStage.SingleError,
                            Detail = ex.Message,
                        };
                        still.Add(t);
                        if (IsThrottleError(ex.Message))
                        {
                            outcome.Throttled = true;
                            singleThrottleStreak++;
                            int limit = opt.ThrottleSingleBreak;
                            if (limit > 0 && singleThrottleStreak >= limit)
                            {
                                throttleBreak = true;
                                outcome.BreakByThrottle = true;
                                log?.Invoke(string.Format(
                                    "逐个取链连续 {0} 次被限流/鉴权拒绝，已中止：剩余 {1} 个文件未再尝试，请冷却后重试。",
                                    singleThrottleStreak, pending.Count - i - 1));
                                for (int j = i + 1; j < pending.Count; j++) still.Add(pending[j]);
                                break;
                            }
                        }
                        else singleThrottleStreak = 0;
                    }
                }
                pending = still;
            }

            if (pending.Count > 0)
            {
                log?.Invoke(string.Format("仍有 {0} 个文件未取得直链，逐条原因:", pending.Count));
                foreach (var t in pending)
                {
                    LinkFetchFailure f;
                    outcome.Failures.TryGetValue(t.Fid, out f);
                    log?.Invoke(string.Format("  - {0}  ->  {1}", t.Name, f == null ? "未知" : f.Describe()));
                    outcome.Missing.Add(t);
                }
                logDetail?.Invoke("判断: 接口报错或 code 非 0 多为账号/权限/限流；"
                    + "「无 download_url」多为会员额度或文件被风控；"
                    + "分享直链还可能是分享者已关闭直链，或超出游客可获取的大小限制。");
            }

            // 限流提示：401/412 常被上层文案统一说成「登录态已失效」，这里给出更准确的排查方向。
            if (outcome.Throttled)
            {
                log?.Invoke("提示: 本次取链收到过 401/412/429 限流或鉴权拒绝。若确认登录仍有效，多半是短时风控："
                    + "请暂停 10 分钟以上，并把每批文件数 / 取链并发调小后再试。");
            }

            // ---- 写回缓存：本次取到的链 + 哈希在 TTL 内可被后续操作复用 ----
            foreach (var kv in urls)
                cachePut(kv.Value);

            return outcome;
        }

        /// <summary>错误文案是否属于「接口限流/鉴权拒绝」（401/412/429 及其中文提示）。</summary>
        private static bool IsThrottleError(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            return message.IndexOf("401", StringComparison.Ordinal) >= 0
                || message.IndexOf("412", StringComparison.Ordinal) >= 0
                || message.IndexOf("429", StringComparison.Ordinal) >= 0
                || message.IndexOf("登录态已失效", StringComparison.Ordinal) >= 0
                || message.IndexOf("请求被拦截", StringComparison.Ordinal) >= 0
                || message.IndexOf("过于频繁", StringComparison.Ordinal) >= 0
                || message.IndexOf("限流", StringComparison.Ordinal) >= 0
                || message.IndexOf("风控", StringComparison.Ordinal) >= 0;
        }
    }
}

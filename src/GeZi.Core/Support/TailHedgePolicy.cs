using System;

namespace GeZi.Core.Support
{
    /// <summary>
    /// P0/GZ-002 尾部对冲的硬边界与触发参数。
    /// 只处理“已经进入小尾区间、单连接却明显喂不饱”的分片；正常高速路径不经过这里。
    /// </summary>
    public static class TailHedgePolicy
    {
        /// <summary>最多拿多少字节做一次私有缓冲竞速。超过它仍是普通流式读取，避免尾部变成内存黑洞。</summary>
        public const long MaxRemainingBytes = 8L * 1024 * 1024;
        /// <summary>至少观察一个完整窗口才下结论，避免把正常首包延迟误判为慢尾。</summary>
        public const int ObserveWindowMs = 600;
        /// <summary>最近窗口低于此有效速率才考虑增加候选；正常满速尾部不会付费。</summary>
        public const long TriggerBps = 512L * 1024;
        /// <summary>总候选数（含最先启动的主候选）。</summary>
        public const int MaxCandidates = 3;
        /// <summary>首轮两个加速候选之间的启动间隔。</summary>
        public const int StaggerMs = 120;
        /// <summary>单任务默认允许同时押注的尾部字节。它只是预留上限，未用到的候选不会分配数组。</summary>
        public const long DefaultMaxReservedBytes = 96L * 1024 * 1024;
        public const int DefaultMaxSessions = 4;
    }

    /// <summary>一次已获准的尾部对冲额度。Release 必须且只需调用一次。</summary>
    public sealed class TailHedgeLease
    {
        private TailHedgeController _owner;
        internal TailHedgeLease(TailHedgeController owner, long rangeBytes, int maxCandidates, int initialDelayMs)
        {
            _owner = owner;
            RangeBytes = rangeBytes;
            MaxCandidates = maxCandidates;
            InitialDelayMs = initialDelayMs;
        }

        public long RangeBytes { get; }
        public int MaxCandidates { get; }
        public int InitialDelayMs { get; }
        internal long ReservedBytes { get; set; }
        internal bool Reported { get; set; }

        internal TailHedgeController Owner { get { return _owner; } }

        public void Report(bool completed, int winnerCandidate, long elapsedMs, long baselineBps,
            long totalFetchedBytes, long winnerBytes, long nowMs)
        {
            TailHedgeController owner = _owner;
            if (owner != null)
                owner.Report(this, completed, winnerCandidate, elapsedMs, baselineBps,
                    totalFetchedBytes, winnerBytes, nowMs);
        }

        public void Release()
        {
            TailHedgeController owner = System.Threading.Interlocked.Exchange(ref _owner, null);
            if (owner != null) owner.ReleaseLease(this);
        }
    }

    /// <summary>
    /// P0/GZ-002 自适应对冲闸门。它不记录任何 URL/凭据/文件名，状态只用于资源边界和退避：
    ///  · 固定上限内才允许开新会话，保证竞速缓冲不会把整机内存吃光；
    ///  · 只有候选确实比原来的慢主连接更快时才继续加码；
    ///  · 连续没有得到有效吞吐收益（典型是服务端全局限速）就减一层候选、拉长间隔；
    ///    再失败进入冷却，冷却后只以更浅的深度探测，成功才恢复深度。
    /// 这些都是进程级共享的，因为同一进程里可能同时有多个下载任务。
    /// </summary>
    public sealed class TailHedgeController
    {
        public static readonly TailHedgeController Global = new TailHedgeController();

        private readonly object _gate = new object();
        private readonly int _maxSessions;
        private readonly long _maxReservedBytes;
        private readonly int _hardMaxCandidates;
        private readonly int _minDelayMs;
        private readonly int _maxDelayMs;
        private int _activeSessions;
        private long _reservedBytes;
        private int _candidateBudget;
        private int _delayMs;
        private int _noGainStreak;
        private int _cooldownStep;
        private long _cooldownUntilMs;
        private long _gainSessions;
        private long _noGainSessions;
        private long _failedSessions;
        private long _hedgeWins;
        private long _primaryWins;
        private long _repeatedBytes;
        private long _deliveredBytes;
        private int _lastWinnerCandidate = -1;
        private int _lastCandidates;

        public TailHedgeController(
            int maxSessions = TailHedgePolicy.DefaultMaxSessions,
            long maxReservedBytes = TailHedgePolicy.DefaultMaxReservedBytes,
            int maxCandidates = TailHedgePolicy.MaxCandidates,
            int minDelayMs = 120,
            int maxDelayMs = 1600)
        {
            if (maxSessions < 1) throw new ArgumentOutOfRangeException("maxSessions");
            if (maxReservedBytes < TailHedgePolicy.MaxRemainingBytes) throw new ArgumentOutOfRangeException("maxReservedBytes");
            if (maxCandidates < 2) throw new ArgumentOutOfRangeException("maxCandidates");
            if (minDelayMs < 1 || maxDelayMs < minDelayMs) throw new ArgumentOutOfRangeException("maxDelayMs");
            _maxSessions = maxSessions;
            _maxReservedBytes = maxReservedBytes;
            _hardMaxCandidates = maxCandidates;
            _candidateBudget = maxCandidates;
            _minDelayMs = minDelayMs;
            _maxDelayMs = maxDelayMs;
            _delayMs = 180;
        }

        /// <summary>尝试为一个尾部小分片预留内存与竞速名额。任何一条不满足都立即拒绝，不阻塞正常下载。</summary>
        public TailHedgeLease TryReserve(long rangeBytes, long nowMs)
        {
            if (rangeBytes <= 0 || rangeBytes > TailHedgePolicy.MaxRemainingBytes) return null;
            lock (_gate)
            {
                if (nowMs < _cooldownUntilMs) return null;
                if (_candidateBudget < 2) return null;
                if (_activeSessions >= _maxSessions) return null;
                long reserve;
                try { reserve = checked(rangeBytes * _candidateBudget); }
                catch (OverflowException) { return null; }
                if (_reservedBytes + reserve > _maxReservedBytes) return null;
                _activeSessions++;
                _reservedBytes += reserve;
                var lease = new TailHedgeLease(this, rangeBytes, _candidateBudget, _delayMs)
                {
                    ReservedBytes = reserve,
                };
                _lastCandidates = _candidateBudget;
                return lease;
            }
        }

        internal void ReleaseLease(TailHedgeLease lease)
        {
            if (lease == null) return;
            lock (_gate)
            {
                if (_activeSessions > 0) _activeSessions--;
                _reservedBytes -= lease.ReservedBytes;
                if (_reservedBytes < 0) _reservedBytes = 0;
            }
        }

        /// <summary>
        /// 上报一次竞速结果。<paramref name="winnerCandidate"/> 仍是从 0 开始的实际获胜候选序号；
        /// <paramref name="baselineBps"/> 是主连接在对冲前实测的有效速度。
        /// 只有对冲候选获胜且端到端耗时明显优于按主连接速度推算的耗时才记为收益。
        /// </summary>
        public void Report(TailHedgeLease lease, bool completed, int winnerCandidate,
            long elapsedMs, long baselineBps, long totalFetchedBytes, long winnerBytes, long nowMs)
        {
            if (lease == null) return;
            lock (_gate)
            {
                if (lease.Reported) return;
                lease.Reported = true;

                if (!completed || elapsedMs < 1 || winnerBytes <= 0)
                {
                    _failedSessions++;
                    _noGainStreak++;
                    Backoff(nowMs, true);
                    return;
                }

                _deliveredBytes += winnerBytes;
                long repeated = totalFetchedBytes - winnerBytes;
                if (repeated < 0) repeated = 0;
                _repeatedBytes += repeated;
                _lastWinnerCandidate = winnerCandidate;

                bool hedgeWon = winnerCandidate > 0;
                if (hedgeWon) _hedgeWins++; else _primaryWins++;

                // 观察窗内主连接一字未进：按最慢的有效尾速作为保守基线，完成本身就是收益；
                // 若新连接也只有几 KB/s，仍会低于该基线而被判为全局限速、进入退避。
                if (baselineBps < 1) baselineBps = Math.Max(1, TailHedgePolicy.TriggerBps / 4);
                // 只用整数/双精度简单计算，避免溢出；预测值加一个 10% 余量再比，微小抖动不算收益。
                double predictedMs = (double)winnerBytes * 1000.0 / baselineBps;
                bool gained = hedgeWon && elapsedMs <= predictedMs * 0.90;
                if (gained)
                {
                    _gainSessions++;
                    _noGainStreak = 0;
                    _cooldownStep = 0;
                    _cooldownUntilMs = 0;
                    _candidateBudget = Math.Min(_hardMaxCandidates, _candidateBudget + 1);
                    _delayMs = Math.Max(_minDelayMs, _delayMs - 30);
                }
                else
                {
                    _noGainSessions++;
                    _noGainStreak++;
                    Backoff(nowMs, false);
                }
            }
        }

        private void Backoff(long nowMs, bool failed)
        {
            _candidateBudget = Math.Max(2, _candidateBudget - 1);
            _delayMs = Math.Min(_maxDelayMs, _delayMs + 180);
            if (_noGainStreak < 2) return;
            // 连续两次没有真实收益：停止继续加码。冷却后仅保留 1 个对冲候选做低频探测。
            long baseCooldown = 30000L << Math.Min(_cooldownStep, 4);
            if (baseCooldown > 300000L) baseCooldown = 300000L;
            _cooldownUntilMs = nowMs + baseCooldown;
            _cooldownStep++;
            _noGainStreak = 0;
            _candidateBudget = 2;
            if (failed) _candidateBudget = 2;
        }

        public int ActiveSessions { get { lock (_gate) return _activeSessions; } }
        public long ReservedBytes { get { lock (_gate) return _reservedBytes; } }
        public int CandidateBudget { get { lock (_gate) return _candidateBudget; } }
        public int DelayMs { get { lock (_gate) return _delayMs; } }
        public long CooldownUntilMs { get { lock (_gate) return _cooldownUntilMs; } }
        public long GainSessions { get { lock (_gate) return _gainSessions; } }
        public long NoGainSessions { get { lock (_gate) return _noGainSessions; } }
        public long FailedSessions { get { lock (_gate) return _failedSessions; } }
        public long HedgeWins { get { lock (_gate) return _hedgeWins; } }
        public long PrimaryWins { get { lock (_gate) return _primaryWins; } }
        public long RepeatedBytes { get { lock (_gate) return _repeatedBytes; } }
        public long DeliveredBytes { get { lock (_gate) return _deliveredBytes; } }
        public int LastWinnerCandidate { get { lock (_gate) return _lastWinnerCandidate; } }
        public int LastCandidates { get { lock (_gate) return _lastCandidates; } }

        public string Describe(long nowMs)
        {
            lock (_gate)
            {
                return string.Format(
                    "候选上限 {0}，间隔 {1} ms，收益 {2} 次，无收益 {3} 次，失败 {4} 次，"
                    + "对冲获胜 {5} / 原主获胜 {6}，重复下载 {7} 字节；{8}",
                    _candidateBudget, _delayMs, _gainSessions, _noGainSessions, _failedSessions,
                    _hedgeWins, _primaryWins, _repeatedBytes,
                    nowMs < _cooldownUntilMs
                        ? "冷却中，剩余 " + ((_cooldownUntilMs - nowMs + 999) / 1000) + " 秒"
                        : "可探测");
            }
        }
    }
}

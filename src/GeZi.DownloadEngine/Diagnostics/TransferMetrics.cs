using System;

namespace GeZi.DownloadEngine.Diagnostics
{
    /// <summary>P0/GZ-001：一次任务内的连接首包、重试分类与尾部竞速轻量计数（无URL/凭据）。</summary>
    public sealed class TransferMetrics
    {
        private readonly object _gate = new object();
        private readonly long[] _ttfbBuckets = new long[8];
        private long _opened, _headersOk, _openFailed, _openCanceled, _httpError;
        private long _ttfbSamples, _ttfbTotalMs, _ttfbMin = long.MaxValue, _ttfbMax;
        private long _retryReadTimeout, _retryTransportClosed, _retryTransportError;
        private long _retryRangeIgnored, _retrySlowReconnect, _retryLinkStalled;
        private long _hedgeSessions, _hedgeWins, _hedgeFailed, _hedgeRepeatedBytes;

        // 0..7：<=50, <=100, <=250, <=500, <=1000, <=2000, <=5000, >5000 ms
        private static readonly int[] Edges = { 50, 100, 250, 500, 1000, 2000, 5000 };

        public void RecordOpen(long elapsedMs, int statusCode)
        {
            if (elapsedMs < 0) elapsedMs = 0;
            lock (_gate)
            {
                _opened++;
                _ttfbSamples++;
                _ttfbTotalMs += elapsedMs;
                if (elapsedMs < _ttfbMin) _ttfbMin = elapsedMs;
                if (elapsedMs > _ttfbMax) _ttfbMax = elapsedMs;
                int bucket = Edges.Length;
                for (int i = 0; i < Edges.Length; i++) { if (elapsedMs <= Edges[i]) { bucket = i; break; } }
                _ttfbBuckets[bucket]++;
                if (statusCode == 206 || statusCode == 200) _headersOk++;
                else { _httpError++; _openFailed++; }
            }
        }

        public void RecordOpenFailure(long elapsedMs, bool canceled)
        {
            lock (_gate)
            {
                _opened++;
                if (canceled) _openCanceled++; else _openFailed++;
            }
        }

        public void RecordRetry(string kind)
        {
            lock (_gate)
            {
                switch (kind)
                {
                    case "read_timeout": _retryReadTimeout++; break;
                    case "transport_closed": _retryTransportClosed++; break;
                    case "transport_error": _retryTransportError++; break;
                    case "range_ignored": _retryRangeIgnored++; break;
                    case "slow_reconnect": _retrySlowReconnect++; break;
                    case "link_stalled": _retryLinkStalled++; break;
                }
            }
        }

        public void RecordHedge(bool completed, bool hedgeWon, long repeatedBytes)
        {
            lock (_gate)
            {
                _hedgeSessions++;
                if (!completed) _hedgeFailed++;
                else if (hedgeWon) _hedgeWins++;
                if (repeatedBytes > 0) _hedgeRepeatedBytes += repeatedBytes;
            }
        }

        public TransferMetricsSnapshot Snapshot()
        {
            lock (_gate)
            {
                return new TransferMetricsSnapshot
                {
                    Opened = _opened,
                    HeadersOk = _headersOk,
                    OpenFailed = _openFailed,
                    OpenCanceled = _openCanceled,
                    HttpError = _httpError,
                    TtfbSamples = _ttfbSamples,
                    TtfbTotalMs = _ttfbTotalMs,
                    TtfbMinMs = _ttfbSamples > 0 ? _ttfbMin : 0,
                    TtfbMaxMs = _ttfbMax,
                    TtfbBuckets = (long[])_ttfbBuckets.Clone(),
                    RetryReadTimeout = _retryReadTimeout,
                    RetryTransportClosed = _retryTransportClosed,
                    RetryTransportError = _retryTransportError,
                    RetryRangeIgnored = _retryRangeIgnored,
                    RetrySlowReconnect = _retrySlowReconnect,
                    RetryLinkStalled = _retryLinkStalled,
                    HedgeSessions = _hedgeSessions,
                    HedgeWins = _hedgeWins,
                    HedgeFailed = _hedgeFailed,
                    HedgeRepeatedBytes = _hedgeRepeatedBytes,
                };
            }
        }
    }

    public sealed class TransferMetricsSnapshot
    {
        public long Opened { get; set; }
        public long HeadersOk { get; set; }
        public long OpenFailed { get; set; }
        public long OpenCanceled { get; set; }
        public long HttpError { get; set; }
        public long TtfbSamples { get; set; }
        public long TtfbTotalMs { get; set; }
        public long TtfbMinMs { get; set; }
        public long TtfbMaxMs { get; set; }
        public long[] TtfbBuckets { get; set; }
        public long RetryReadTimeout { get; set; }
        public long RetryTransportClosed { get; set; }
        public long RetryTransportError { get; set; }
        public long RetryRangeIgnored { get; set; }
        public long RetrySlowReconnect { get; set; }
        public long RetryLinkStalled { get; set; }
        public long HedgeSessions { get; set; }
        public long HedgeWins { get; set; }
        public long HedgeFailed { get; set; }
        public long HedgeRepeatedBytes { get; set; }
        public double TtfbAverageMs { get { return TtfbSamples > 0 ? (double)TtfbTotalMs / TtfbSamples : 0; } }
    }
}

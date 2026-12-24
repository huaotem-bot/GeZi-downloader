using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Support;
using GeZi.DownloadEngine;
using GeZi.DownloadEngine.Framework;
using GeZi.DownloadEngine.Storage;

namespace GeZi.SelfTest
{
    internal static partial class Program
    {
        private static void TestTailHedgeController()
        {
            long range = 2L * 1024 * 1024;
            var ctrl = new TailHedgeController(2, 10L * 1024 * 1024, 3, 120, 1600);
            TailHedgeLease a = ctrl.TryReserve(range, 1000);
            Check("hedgectl.reserved", a != null && ctrl.ActiveSessions == 1
                && ctrl.ReservedBytes == 6L * 1024 * 1024 && a.MaxCandidates == 3,
                ctrl.Describe(0));
            Check("hedgectl.memory_bound", ctrl.TryReserve(range, 1000) == null && ctrl.ActiveSessions == 1,
                "第二个会话会超过10MiB硬上限，必须直接拒绝");

            a.Report(true, 1, 180, 128 * 1024, range + range / 2, range, 2000);
            Check("hedgectl.gain_rewarded", ctrl.GainSessions == 1 && ctrl.NoGainSessions == 0
                && ctrl.HedgeWins == 1 && ctrl.DelayMs == 150 && ctrl.CandidateBudget == 3,
                ctrl.Describe(2000));
            Check("hedgectl.repeated_accounted", ctrl.RepeatedBytes == range / 2, ctrl.Describe(2000));
            a.Release();
            a.Release(); // 幂等
            Check("hedgectl.release_exact", ctrl.ActiveSessions == 0 && ctrl.ReservedBytes == 0, ctrl.Describe(2000));

            TailHedgeLease b = ctrl.TryReserve(range, 3000);
            Check("hedgectl.reuse_after_release", b != null, "释放后额度必须可再次使用");
            b.Report(true, 0, 180, 128 * 1024, range, range, 4000); // 原主候选赢：无有效收益
            Check("hedgectl.first_no_gain_backs_off", ctrl.NoGainSessions == 1 && ctrl.CandidateBudget == 2
                && ctrl.DelayMs > 150, ctrl.Describe(4000));
            TailHedgeLease c = ctrl.TryReserve(range, 5000);
            Check("hedgectl.shallower_retry_allowed", c != null && c.MaxCandidates == 2, ctrl.Describe(5000));
            long predictedMs = (long)((double)range * 1000.0 / (128 * 1024)); // 16000ms 理论值，不算收益
            c.Report(true, 1, predictedMs, 128 * 1024, range, range, 40000);
            Check("hedgectl.no_gain_enters_cooldown", ctrl.CooldownUntilMs == 70000 && ctrl.CandidateBudget == 2,
                ctrl.Describe(40000));
            b.Release();
            c.Release();
            Check("hedgectl.cooldown_blocks", ctrl.TryReserve(range, 50000) == null,
                "全局限速（连续两次没有端到端收益）后应停止继续加码");
            TailHedgeLease d = ctrl.TryReserve(range, 70000);
            Check("hedgectl.cooldown_probe_one_hedge", d != null && d.MaxCandidates == 2,
                ctrl.Describe(70000));
            d.Report(true, 1, 200, 128 * 1024, range, range, 71000);
            Check("hedgectl.gain_restores_depth", ctrl.CandidateBudget == 3 && ctrl.DelayMs == 480
                && ctrl.CooldownUntilMs == 0, ctrl.Describe(71000));
            d.Release();
            Check("hedgectl.final_clean", ctrl.ActiveSessions == 0 && ctrl.ReservedBytes == 0, ctrl.Describe(71000));
        }

        private static void TestTailHedgeIntegration()
        {
            const int size = 256 * 1024;
            byte[] expected = TailHedgeRangeServer.BuildData(size);

            // 1) 慢主连接 → 独立候选完整获胜；唯一赢家提交后文件逐字节一致，慢连接被真正取消。
            using (var server = new TailHedgeRangeServer(expected, TailHedgeMode.Hedge))
            {
                var ctrl = new TailHedgeController(2, 32L * 1024 * 1024, 3, 120, 1600);
                var metrics = new GeZi.DownloadEngine.Diagnostics.TransferMetrics();
                string path = Path.Combine(_tmp, "tail-hedge-success.bin");
                var storage = new SharedFileStorage(path, size, 8L * 1024 * 1024, null);
                try
                {
                    var cfg = new DownloadConfiguration { BufferBlockSize = 64 * 1024, MaxSpeedReconnects = 0 };
                    cfg.TransferMetrics = metrics;
                    cfg.RequestConfiguration.Timeout = 5000;
                    var chunk = new Chunk(0, size - 1) { Timeout = 5000, MaxTryAgainOnFailover = 10 };
                    var downloader = new ChunkDownloader(chunk, cfg, storage, null, null, null, "",
                        ctrl, size);
                    var watch = Stopwatch.StartNew();
                    Chunk result = downloader.Download(new Request(server.Url), new PauseTokenSource().Token,
                        CancellationToken.None).GetAwaiter().GetResult();
                    watch.Stop();
                    storage.FlushAsync(force: true).GetAwaiter().GetResult();
                    byte[] actual = ReadSharedBytes(path);
                    Check("hedgeintegration.winner_content", actual.Length == size && actual.SequenceEqual(expected),
                        "赢家写入后的逐字节校验失败");
                    Check("hedgeintegration.position_single_commit", chunk.Position == size && result == chunk
                        && chunk.IsDownloadCompleted(), "Position=" + chunk.Position);
                    Check("hedgeintegration.faster_than_single",
                        watch.ElapsedMilliseconds < 5000 && server.AbortedConnections >= 1,
                        "elapsed=" + watch.ElapsedMilliseconds + " aborted=" + server.AbortedConnections);
                    Check("hedgeintegration.real_hedge_win", ctrl.HedgeWins == 1 && ctrl.GainSessions == 1
                        && ctrl.ActiveSessions == 0 && ctrl.ReservedBytes == 0,
                        ctrl.Describe(0) + " requests=" + server.Requests);
                    Check("hedgeintegration.failover_not_charged", chunk.FailoverCount == 0
                        && chunk.SpeedReconnectCount == 0,
                        "failover=" + chunk.FailoverCount + " speed=" + chunk.SpeedReconnectCount);
                    Check("hedgeintegration.durable_after_flush",
                        storage.GetDurablePosition(0, size) == size, "durable=" + storage.GetDurablePosition(0, size));
                    var ms = metrics.Snapshot();
                    Check("hedgeintegration.metrics_classified", ms.Opened >= 2 && ms.HeadersOk >= 2
                        && ms.TtfbSamples >= 2 && ms.TtfbBuckets.Sum() == ms.TtfbSamples
                        && ms.HedgeSessions == 1 && ms.HedgeWins == 1 && ms.HedgeRepeatedBytes >= 0
                        && ms.RetryReadTimeout == 0 && ms.RetrySlowReconnect == 0,
                        "opened=" + ms.Opened + " ok=" + ms.HeadersOk + " ttfb=" + ms.TtfbSamples
                        + " hedge=" + ms.HedgeSessions + "/" + ms.HedgeWins);
                }
                finally { storage.Dispose(); }
            }

            // 2) 竞速进行中暂停：取消并收尾所有候选，Position 冻结；恢复后重下正确，不记错误/不扣预算。
            using (var server = new TailHedgeRangeServer(expected, TailHedgeMode.AllSlow))
            {
                var ctrl = new TailHedgeController(2, 32L * 1024 * 1024, 3, 120, 1600);
                var pause = new PauseTokenSource();
                string path = Path.Combine(_tmp, "tail-hedge-pause.bin");
                var storage = new SharedFileStorage(path, size, 8L * 1024 * 1024, null);
                try
                {
                    var cfg = new DownloadConfiguration { BufferBlockSize = 64 * 1024, MaxSpeedReconnects = 0 };
                    cfg.RequestConfiguration.Timeout = 5000;
                    var chunk = new Chunk(0, size - 1) { Timeout = 5000, MaxTryAgainOnFailover = 10 };
                    var downloader = new ChunkDownloader(chunk, cfg, storage, null, null, null, "",
                        ctrl, size);
                    Task<Chunk> running = Task.Run(() => downloader.Download(new Request(server.Url), pause.Token,
                        CancellationToken.None));
                    bool racing = SpinWait.SpinUntil(() => server.Requests >= 3 || running.IsCompleted, 4000);
                    Check("hedgeintegration.pause_scenario_racing", racing && !running.IsCompleted,
                        "requests=" + server.Requests + " completed=" + running.IsCompleted);
                    pause.Pause();
                    Thread.Sleep(350);
                    long frozen = Interlocked.Read(ref chunk.PositionRaw);
                    int requestsAtPause = server.Requests;
                    Thread.Sleep(650);
                    Check("hedgeintegration.pause_freezes_position",
                        Interlocked.Read(ref chunk.PositionRaw) == frozen && !running.IsCompleted,
                        "frozen=" + frozen + " now=" + chunk.Position);
                    Check("hedgeintegration.pause_cancels_candidates",
                        ctrl.ActiveSessions == 0 && ctrl.ReservedBytes == 0 && !chunk.TailHedgeClaimed,
                        ctrl.Describe(0));
                    server.Mode = TailHedgeMode.AllFast;
                    pause.Resume();
                    bool finished = running.Wait(6000);
                    Check("hedgeintegration.pause_resume_finishes", finished, "恢复后6秒内应正常完成");
                    if (finished)
                    {
                        storage.FlushAsync(force: true).GetAwaiter().GetResult();
                        Check("hedgeintegration.pause_resume_content", ReadSharedBytes(path).SequenceEqual(expected),
                            "暂停恢复后的文件内容错误");
                        Check("hedgeintegration.pause_no_retry_charge", chunk.FailoverCount == 0
                            && chunk.SpeedReconnectCount == 0 && ctrl.FailedSessions == 0 && ctrl.NoGainSessions == 0,
                            "failover=" + chunk.FailoverCount + " " + ctrl.Describe(0));
                    }
                    Check("hedgeintegration.pause_extra_requests_did_not_explode",
                        server.Requests - requestsAtPause < 10, "new requests=" + (server.Requests - requestsAtPause));
                }
                finally { storage.Dispose(); }
            }

            // 2b) 没有尾部竞速的普通慢流也在暂停瞬间断 IO；异常关闭不能被误记成网络失败。
            using (var server = new TailHedgeRangeServer(expected, TailHedgeMode.AllSlow))
            {
                var pause = new PauseTokenSource();
                string path = Path.Combine(_tmp, "plain-pause-stream.bin");
                var storage = new SharedFileStorage(path, size, 8L * 1024 * 1024, null);
                try
                {
                    var cfg = new DownloadConfiguration { BufferBlockSize = 64 * 1024, MaxSpeedReconnects = 0 };
                    cfg.RequestConfiguration.Timeout = 5000;
                    var chunk = new Chunk(0, size - 1) { Timeout = 5000, MaxTryAgainOnFailover = 10 };
                    var downloader = new ChunkDownloader(chunk, cfg, storage, null, null, null, "",
                        null, size);
                    Task<Chunk> running = Task.Run(() => downloader.Download(new Request(server.Url), pause.Token,
                        CancellationToken.None));
                    bool started = SpinWait.SpinUntil(() => server.Requests >= 1 || running.IsCompleted, 3000);
                    Thread.Sleep(250);
                    pause.Pause();
                    Thread.Sleep(350);
                    long frozen = Interlocked.Read(ref chunk.PositionRaw);
                    Thread.Sleep(600);
                    Check("plainpause.read_stream_frozen", started && !running.IsCompleted
                        && Interlocked.Read(ref chunk.PositionRaw) == frozen,
                        "pos=" + chunk.Position + " frozen=" + frozen + " completed=" + running.IsCompleted);
                    server.Mode = TailHedgeMode.AllFast;
                    pause.Resume();
                    bool finished = running.Wait(6000);
                    Check("plainpause.resume_correct", finished, "普通流暂停恢复失败");
                    if (finished)
                    {
                        storage.FlushAsync(force: true).GetAwaiter().GetResult();
                        Check("plainpause.no_retry_charge", ReadSharedBytes(path).SequenceEqual(expected)
                            && chunk.FailoverCount == 0 && chunk.SpeedReconnectCount == 0,
                            "fd=" + chunk.FailoverCount + " sr=" + chunk.SpeedReconnectCount);
                    }
                }
                finally { storage.Dispose(); }
            }

            // 3) 所有竞速候选失败：不计入主任务重试预算，回普通 Range 自愈并仍产出正确文件。
            using (var server = new TailHedgeRangeServer(expected, TailHedgeMode.HedgeCandidatesFail))
            {
                var ctrl = new TailHedgeController(2, 32L * 1024 * 1024, 3, 120, 1600);
                string path = Path.Combine(_tmp, "tail-hedge-fallback.bin");
                var storage = new SharedFileStorage(path, size, 8L * 1024 * 1024, null);
                try
                {
                    var cfg = new DownloadConfiguration { BufferBlockSize = 64 * 1024, MaxSpeedReconnects = 0 };
                    cfg.RequestConfiguration.Timeout = 5000;
                    var chunk = new Chunk(0, size - 1) { Timeout = 5000, MaxTryAgainOnFailover = 10 };
                    var downloader = new ChunkDownloader(chunk, cfg, storage, null, null, null, "",
                        ctrl, size);
                    Chunk result = downloader.Download(new Request(server.Url), new PauseTokenSource().Token,
                        CancellationToken.None).GetAwaiter().GetResult();
                    storage.FlushAsync(force: true).GetAwaiter().GetResult();
                    Check("hedgeintegration.fallback_content", ReadSharedBytes(path).SequenceEqual(expected),
                        "候选全失败后的普通续读内容错误");
                    Check("hedgeintegration.fallback_no_retry_charge", chunk.Position == size
                        && chunk.FailoverCount == 0 && chunk.SpeedReconnectCount == 0 && ctrl.FailedSessions == 1,
                        "pos=" + chunk.Position + " failover=" + chunk.FailoverCount + " " + ctrl.Describe(0));
                    Check("hedgeintegration.fallback_retries_closed", server.FailedResponses >= 3
                        && server.Requests >= 5, "requests=" + server.Requests + " failed=" + server.FailedResponses);
                }
                finally { storage.Dispose(); }
            }
        }

        private static byte[] ReadSharedBytes(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// 真正从 FusionDownloader 的生产入口跑一次隔离回环：建配置、分片、写盘、校验、诊断、恢复元数据
        /// 全部走正式路径。只把服务端换成127.0.0.1模拟源，不触碰任何真实账号或用户下载。
        /// </summary>
        private static void TestFusionTailHedgeEndToEnd()
        {
            const int size = 256 * 1024;
            byte[] expected = TailHedgeRangeServer.BuildData(size);
            using (var server = new TailHedgeRangeServer(expected, TailHedgeMode.Hedge))
            {
                string dir = Path.Combine(_tmp, "fusion-hedge");
                Directory.CreateDirectory(dir);
                string dest = Path.Combine(dir, "fusion-hedge.bin");
                var job = new GeZi.DownloadEngine.DownloadJob
                {
                    Name = "fusion-hedge.bin",
                    Url = server.Url,
                    Dest = dest,
                    SkipPersist = true,
                };
                var logs = new List<string>();
                var diags = new List<DiagnosticsSnapshot>();
                var watch = Stopwatch.StartNew();
                DownloadResult result = FusionDownloader.DownloadAsync(job, 1, null, job.Cancel.Token, job.Pause,
                    StorageMode.Shared, 0, null, null, null, s => { lock (logs) logs.Add(s); },
                    null, d => { lock (diags) diags.Add(d); }).GetAwaiter().GetResult();
                watch.Stop();
                Check("fusione2e.ok", result != null && result.Ok, result != null ? result.Message : "null");
                Check("fusione2e.content_and_durable",
                    File.Exists(dest) && File.ReadAllBytes(dest).SequenceEqual(expected),
                    "正式入口下载出的文件不正确");
                bool hedgeLogged;
                lock (logs) hedgeLogged = logs.Any(x => x != null && x.Contains("尾部对冲成功"));
                Check("fusione2e.hedge_exercised", hedgeLogged && TailHedgeController.Global.HedgeWins >= 1
                    && watch.ElapsedMilliseconds < 5000,
                    "elapsed=" + watch.ElapsedMilliseconds + " " + TailHedgeController.Global.Describe(0));
                bool metricsSeen;
                string metricsDetail;
                lock (diags)
                {
                    metricsSeen = diags.Any(d => d != null && d.Transfer != null
                        && d.Transfer.Opened >= 2 && d.Transfer.TtfbSamples >= 1
                        && d.Transfer.TtfbBuckets.Sum() == d.Transfer.TtfbSamples);
                    metricsDetail = "diagCount=" + diags.Count;
                    if (diags.Count > 0 && diags[diags.Count - 1].Transfer != null)
                    {
                        var dm = diags[diags.Count - 1].Transfer;
                        metricsDetail += " opened=" + dm.Opened + " ttfb=" + dm.TtfbSamples
                            + " buckets=" + string.Join(",", dm.TtfbBuckets ?? new long[0]);
                    }
                }
                Check("fusione2e.diagnostics_carry_metrics", metricsSeen, "生产诊断回调没有带上逐连指标 " + metricsDetail);
                Check("fusione2e.no_resume_left_on_success", !File.Exists(dest + ".geziresume"),
                    "成功完成后不应残留续传元数据");
            }
        }
    }

    internal enum TailHedgeMode { Hedge, AllSlow, AllFast, HedgeCandidatesFail }

    /// <summary>只监听127.0.0.1的本地Range测试源，不访问外网/用户目录。</summary>
    internal sealed class TailHedgeRangeServer : IDisposable
    {
        private readonly byte[] _data;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<int, TcpClient> _clients = new ConcurrentDictionary<int, TcpClient>();
        private int _requests;
        private int _aborted;
        private int _failed;
        private int _dataRequests;
        private int _nextClient;
        public volatile TailHedgeMode Mode;

        public TailHedgeRangeServer(byte[] data, TailHedgeMode mode)
        {
            _data = data;
            Mode = mode;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run(AcceptLoop);
        }

        public int Port { get; private set; }
        public string Url { get { return "http://127.0.0.1:" + Port + "/tail.bin"; } }
        public int Requests { get { return Volatile.Read(ref _requests); } }
        public int AbortedConnections { get { return Volatile.Read(ref _aborted); } }
        public int FailedResponses { get { return Volatile.Read(ref _failed); } }

        public static byte[] BuildData(int size)
        {
            var b = new byte[size];
            for (int i = 0; i < size; i++) b[i] = (byte)((i * 31 + 7) % 251);
            return b;
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }
                int id = Interlocked.Increment(ref _nextClient);
                _clients[id] = c;
                _ = Task.Run(() => Serve(id, c));
            }
        }

        private async Task Serve(int clientId, TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    var head = new StringBuilder();
                    var buf = new byte[4096];
                    while (head.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
                    {
                        int n = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                        if (n <= 0) return;
                        head.Append(Encoding.ASCII.GetString(buf, 0, n));
                        if (head.Length > 32768) return;
                    }
                    Interlocked.Increment(ref _requests);
                    TailHedgeMode mode = Mode;
                    long start = 0, end = _data.Length - 1;
                    foreach (string rawLine in head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = rawLine.Trim();
                        if (!line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) continue;
                        string range = line.Substring(6).Trim();
                        if (range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) range = range.Substring(6);
                        string[] ab = range.Split('-');
                        long.TryParse(ab[0], out start);
                        if (ab.Length > 1) long.TryParse(ab[1], out end);
                    }
                    if (start < 0 || end < start || end >= _data.Length) { start = 0; end = _data.Length - 1; }
                    int len = (int)(end - start + 1);
                    // Range:bytes=0-0 是元数据探测，不算数据连接；它总是秒回，避免污染慢主连接模型。
                    int ordinal = len <= 1 ? 0 : Interlocked.Increment(ref _dataRequests);

                    if (ordinal > 0 && mode == TailHedgeMode.HedgeCandidatesFail && ordinal >= 2 && ordinal <= 4)
                    {
                        byte[] rejection = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(rejection, 0, rejection.Length).ConfigureAwait(false);
                        Interlocked.Increment(ref _failed);
                        return;
                    }

                    bool slow = ordinal > 0 && ((mode == TailHedgeMode.AllSlow)
                        || ((mode == TailHedgeMode.Hedge || mode == TailHedgeMode.HedgeCandidatesFail) && ordinal == 1)
                        || (mode == TailHedgeMode.Hedge && ordinal == 2));
                    int piece = mode == TailHedgeMode.Hedge && ordinal == 2 ? 4096 : 2048;
                    int delay = mode == TailHedgeMode.Hedge && ordinal == 2 ? 15 : 55;
                    string header = "HTTP/1.1 206 Partial Content\r\n"
                        + "Content-Range: bytes " + start + "-" + end + "/" + _data.Length + "\r\n"
                        + "Content-Length: " + len + "\r\nETag: \"hedge-v1\"\r\nAccept-Ranges: bytes\r\n"
                        + "Connection: close\r\n\r\n";
                    byte[] hb = Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(hb, 0, hb.Length).ConfigureAwait(false);
                    if (!slow)
                    {
                        await stream.WriteAsync(_data, (int)start, len).ConfigureAwait(false);
                        await stream.FlushAsync().ConfigureAwait(false);
                        return;
                    }
                    for (int off = 0; off < len; off += piece)
                    {
                        int take = Math.Min(piece, len - off);
                        await stream.WriteAsync(_data, (int)start + off, take).ConfigureAwait(false);
                        await stream.FlushAsync().ConfigureAwait(false);
                        if (off + take < len)
                            await Task.Delay(delay, _cts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                if (!_cts.IsCancellationRequested) Interlocked.Increment(ref _aborted);
            }
            finally
            {
                TcpClient ignored;
                _clients.TryRemove(clientId, out ignored);
                try { client.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            foreach (TcpClient c in _clients.Values)
            {
                try { c.Close(); } catch { }
            }
            _clients.Clear();
        }
    }
}

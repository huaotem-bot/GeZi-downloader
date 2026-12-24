using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

// 隔离的尾部对冲原型：只监听 127.0.0.1 的随机端口，不访问外网，不读写用户下载目录。
int port = LoopbackRangeServer.Start(256 * 1024);
string url = $"http://127.0.0.1:{port}/tail.bin";
byte[] expected = LoopbackRangeServer.Expected(0, 256 * 1024);
try
{
    var client = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 32 })
    { Timeout = Timeout.InfiniteTimeSpan };
    var baselineWatch = Stopwatch.StartNew();
    byte[] baseline = await HedgedRangeFetcher.FetchAsync(client, url, 0, 256 * 1024 - 1, hedges: 0, hedgeDelayMs: 150);
    baselineWatch.Stop();
    Check("baseline.bytes_correct", baseline.AsSpan().SequenceEqual(expected), "baseline content mismatch");

    var hedgeWatch = Stopwatch.StartNew();
    byte[] winner = await HedgedRangeFetcher.FetchAsync(client, url, 0, 256 * 1024 - 1, hedges: 3, hedgeDelayMs: 150);
    hedgeWatch.Stop();
    Check("hedge.bytes_correct", winner.AsSpan().SequenceEqual(expected), "winner content mismatch");
    Console.WriteLine($"baseline_ms={baselineWatch.ElapsedMilliseconds} hedged_ms={hedgeWatch.ElapsedMilliseconds} aborted_slow={(await LoopbackRangeServer.WaitForAborted(1500))}");
    Check("hedge.faster_than_throttled_single", hedgeWatch.ElapsedMilliseconds < baselineWatch.ElapsedMilliseconds / 2,
        $"hedge {hedgeWatch.ElapsedMilliseconds}ms not materially faster than baseline {baselineWatch.ElapsedMilliseconds}ms");
    Console.WriteLine("HEDGE_PROTOTYPE_OK");
}
finally { LoopbackRangeServer.Stop(); }

static void Check(string name, bool ok, string detail)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) throw new Exception(name + ": " + detail);
}

static class HedgedRangeFetcher
{
    public static async Task<byte[]> FetchAsync(HttpClient http, string url, long start, long end,
        int hedges, int hedgeDelayMs)
    {
        using var group = new CancellationTokenSource();
        var attempts = new List<Task<byte[]>>();
        attempts.Add(Start(http, url, start, end, 0, group.Token));
        // 先让主连接证明自己；到期仍未完成才启动有界候选。生产接入时应再以持续有效字节速率决定。
        await Task.Delay(hedgeDelayMs);
        for (int i = 1; i <= hedges && !group.IsCancellationRequested; i++)
            attempts.Add(Start(http, url, start, end, i, group.Token));

        var pending = new HashSet<Task<byte[]>>(attempts);
        while (pending.Count > 0)
        {
            Task<byte[]> done = await Task.WhenAny(pending);
            pending.Remove(done);
            if (!done.IsCompletedSuccessfully) continue;
            byte[] winner = done.Result;
            group.Cancel(); // 赢家完整并校验后立刻取消其他候选，关闭慢 socket。
            foreach (Task<byte[]> t in pending) { try { await t; } catch { } }
            return winner;
        }
        throw new IOException("所有尾部候选均失败");
    }

    private static Task<byte[]> Start(HttpClient http, string url, long start, long end, int id, CancellationToken ct)
        => Task.Run(async () =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url + "?attempt=" + id);
            req.Headers.TryAddWithoutValidation("Range", $"bytes={start}-{end}");
            using HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)resp.StatusCode != 206) throw new IOException("HTTP " + (int)resp.StatusCode);
            await using Stream s = await resp.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms, ct);
            byte[] data = ms.ToArray();
            if (data.Length != end - start + 1) throw new IOException("长度不符 " + data.Length);
            return data;
        }, ct);
}

static class LoopbackRangeServer
{
    private static TcpListener _listener;
    private static CancellationTokenSource _cts;
    private static int _aborted;
    private static int _completed;

    public static byte[] Expected(int start, int length)
    {
        var b = new byte[length];
        for (int i = 0; i < length; i++) b[i] = (byte)((start + i) * 31 % 251);
        return b;
    }

    public static int Start(int size)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _ = Task.Run(AcceptLoop);
        return ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public static async Task<int> WaitForAborted(int ms)
    {
        await Task.Delay(ms);
        return Volatile.Read(ref _aborted);
    }

    public static void Stop() { _cts?.Cancel(); _listener?.Stop(); }

    private static async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => Serve(c));
        }
    }

    private static async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                using NetworkStream s = client.GetStream();
                var buf = new byte[8192];
                int n = await s.ReadAsync(buf);
                string head = Encoding.ASCII.GetString(buf, 0, n);
                string first = head.Split("\r\n")[0];
                string[] parts = first.Split(' ');
                string query = parts.Length > 1 ? parts[1] : "";
                int attempt = 0;
                int q = query.IndexOf("attempt=", StringComparison.Ordinal);
                if (q >= 0) int.TryParse(query.Substring(q + 8), out attempt);
                int dash = head.IndexOf("Range: bytes=", StringComparison.OrdinalIgnoreCase);
                long start = 0, end = 255;
                if (dash >= 0)
                {
                    string rr = head.Substring(dash + 13).Split('\r')[0].Trim();
                    string[] ab = rr.Split('-');
                    long.TryParse(ab[0], out start);
                    long.TryParse(ab.Length > 1 ? ab[1] : "255", out end);
                }
                int len = (int)(end - start + 1);
                byte[] payload = Expected((int)start, len);
                string header = "HTTP/1.1 206 Partial Content\r\nContent-Length: " + len
                    + "\r\nContent-Range: bytes " + start + "-" + end + "/" + 262144
                    + "\r\nConnection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(header);
                await s.WriteAsync(hb);
                // 仅 attempt=0 被刻意限成约 40KiB/s；对冲候选走正常本地回环速度。
                int chunk = attempt == 0 ? 4096 : len;
                for (int off = 0; off < len; off += chunk)
                {
                    int take = Math.Min(chunk, len - off);
                    await s.WriteAsync(payload.AsMemory(off, take));
                    await s.FlushAsync();
                    if (attempt == 0 && off + take < len) await Task.Delay(100);
                }
                Interlocked.Increment(ref _completed);
            }
            catch { Interlocked.Increment(ref _aborted); }
        }
    }
}

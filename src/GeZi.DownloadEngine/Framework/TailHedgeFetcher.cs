using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Support;
using GeZi.DownloadEngine.Diagnostics;
using GeZi.DownloadEngine.Transport;
using GeZi.DownloadEngine.Validation;

namespace GeZi.DownloadEngine.Framework;

internal sealed class TailHedgeFetchResult
{
    public byte[] Data;
    public int WinnerCandidate = -1;
    public int CandidatesStarted;
    public int CandidatesAborted;
    public int CandidatesFailed;
    public long ElapsedMs;
    public long TotalFetchedBytes;
    public long WinnerBytes;
}

/// <summary>
/// P0/GZ-002：小尾区间的独立缓冲 Range 竞速。
/// 每个候选只拿到自己的 ChunkRequest 和字节数组，绝不直接写文件；只有完整收到期望长度、
/// 经过 If-Range / Content-Range 校验的赢家才会返回给 ChunkDownloader，由其唯一地提交落盘。
/// 输家取消后必须全部收尾（socket 释放、任务观察完异常）才返回。
/// </summary>
internal static class TailHedgeFetcher
{
    private sealed class Attempt
    {
        public int Id;
        public byte[] Data;
        public string Failure;
        public long BytesRead;
        public bool Aborted;
    }

    public static async Task<TailHedgeFetchResult> FetchAsync(
        IChunkTransport transport,
        IContentValidator validator,
        string validatorValue,
        ChunkRequest template,
        long start,
        long end,
        long expectedTotal,
        TailHedgeLease lease,
        PauseToken pause,
        CancellationToken cancel,
        TransferMetrics metrics = null)
    {
        if (transport == null) throw new ArgumentNullException("transport");
        if (template == null) throw new ArgumentNullException("template");
        if (lease == null) throw new ArgumentNullException("lease");
        if (end < start) throw new ArgumentOutOfRangeException("end");
        long lengthLong = end - start + 1;
        if (lengthLong <= 0 || lengthLong > int.MaxValue)
            throw new ArgumentOutOfRangeException("end", "非法尾部竞速区间");
        int length = (int)lengthLong;
        int maxCandidates = Math.Max(1, Math.Min(lease.MaxCandidates, TailHedgePolicy.MaxCandidates));
        var clock = Stopwatch.StartNew();

        using (var group = CancellationTokenSource.CreateLinkedTokenSource(cancel, pause.PauseCancellation))
        {
            var tasks = new List<Task<Attempt>>();
            var pending = new HashSet<Task<Attempt>>();
            int launched = 0;
            int nextLaunchAt = lease.InitialDelayMs;

            Task<Attempt> first = StartAsync(0, transport, validator, validatorValue, template,
                start, end, expectedTotal, length, group.Token, metrics);
            tasks.Add(first);
            pending.Add(first);
            launched = 1;

            while (pending.Count > 0 || launched < maxCandidates)
            {
                Task delayTask = null;
                if (launched < maxCandidates)
                {
                    int wait = nextLaunchAt - (int)clock.ElapsedMilliseconds;
                    if (wait <= 0)
                    {
                        Task<Attempt> extra = StartAsync(launched, transport, validator, validatorValue, template,
                            start, end, expectedTotal, length, group.Token, metrics);
                        tasks.Add(extra);
                        pending.Add(extra);
                        launched++;
                        // 第一次额外候选由自适应间隔决定；随后两个候选错峰启动，避免一瞬间的握手尖峰。
                        nextLaunchAt += TailHedgePolicy.StaggerMs;
                        continue;
                    }
                    delayTask = Task.Delay(wait);
                }

                var waitSet = new List<Task>(pending.Count + 1);
                foreach (Task<Attempt> t in pending) waitSet.Add(t);
                if (delayTask != null) waitSet.Add(delayTask);
                Task done = await Task.WhenAny(waitSet).ConfigureAwait(false);
                if (delayTask != null && ReferenceEquals(done, delayTask)) continue;

                Task<Attempt> completed = (Task<Attempt>)done;
                pending.Remove(completed);
                Attempt result = await completed.ConfigureAwait(false);
                if (result == null || result.Data == null || result.Data.Length != length) continue;

                // 完整且校验通过的赢家已出现：先取消其余 socket，再等待它们真正退出。
                group.Cancel();
                Attempt[] all = await Task.WhenAll(tasks).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (pause.IsPaused) throw new PauseInterruptException();

                var outcome = new TailHedgeFetchResult
                {
                    Data = result.Data,
                    WinnerCandidate = result.Id,
                    WinnerBytes = result.BytesRead,
                    ElapsedMs = Math.Max(1, clock.ElapsedMilliseconds),
                };
                foreach (Attempt a in all)
                {
                    outcome.CandidatesStarted++;
                    outcome.TotalFetchedBytes += a.BytesRead;
                    if (a.Aborted) outcome.CandidatesAborted++;
                    else if (a.Failure != null) outcome.CandidatesFailed++;
                }
                return outcome;
            }

            // 没有任何完整候选。等所有任务走完 finally，避免取消关闭动作泄漏到下一轮。
            Attempt[] finished = await Task.WhenAll(tasks).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (pause.IsPaused) throw new PauseInterruptException();
            var failed = new TailHedgeFetchResult();
            foreach (Attempt a in finished)
            {
                failed.CandidatesStarted++;
                failed.TotalFetchedBytes += a.BytesRead;
                if (a.Aborted) failed.CandidatesAborted++;
                else if (a.Failure != null) failed.CandidatesFailed++;
            }
            failed.ElapsedMs = Math.Max(1, clock.ElapsedMilliseconds);
            return failed;
        }
    }

    private static ChunkRequest CloneForCandidate(ChunkRequest template, long start, long end)
    {
        var request = new ChunkRequest
        {
            Url = template.Url,
            Start = start,
            End = end,
            Referer = template.Referer,
            UserAgent = template.UserAgent,
            Origin = template.Origin,
            Cookie = template.Cookie,
            IfRange = template.IfRange,
            TimeoutMs = template.TimeoutMs,
            ConnectionLimit = template.ConnectionLimit,
        };
        if (template.ExtraHeaders != null)
            request.ExtraHeaders = new Dictionary<string, string>(template.ExtraHeaders, StringComparer.OrdinalIgnoreCase);
        return request;
    }

    private static Task<Attempt> StartAsync(
        int id,
        IChunkTransport transport,
        IContentValidator validator,
        string validatorValue,
        ChunkRequest template,
        long start,
        long end,
        long expectedTotal,
        int length,
        CancellationToken groupToken,
        TransferMetrics metrics)
    {
        // 显式 Task.Run 隔离同步阻塞式 transport（例如 OpenSSL）的建连，和原型一样每个候选独立任务。
        return Task.Run(() => RunAsync(id, transport, validator, validatorValue, template,
            start, end, expectedTotal, length, groupToken, metrics));
    }

    private static async Task<Attempt> RunAsync(
        int id,
        IChunkTransport transport,
        IContentValidator validator,
        string validatorValue,
        ChunkRequest template,
        long start,
        long end,
        long expectedTotal,
        int length,
        CancellationToken groupToken,
        TransferMetrics metrics)
    {
        var attempt = new Attempt { Id = id };
        ChunkResponse response = null;
        try
        {
            groupToken.ThrowIfCancellationRequested();
            ChunkRequest request = CloneForCandidate(template, start, end);
            var openClock = Stopwatch.StartNew();
            try
            {
                response = await transport.OpenAsync(request, groupToken).ConfigureAwait(false);
                openClock.Stop();
                metrics?.RecordOpen(openClock.ElapsedMilliseconds, response != null ? response.StatusCode : 0);
            }
            catch (OperationCanceledException)
            {
                openClock.Stop();
                metrics?.RecordOpenFailure(openClock.ElapsedMilliseconds, true);
                throw;
            }
            catch (Exception)
            {
                openClock.Stop();
                metrics?.RecordOpenFailure(openClock.ElapsedMilliseconds, false);
                throw;
            }
            if (response == null || response.Stream == null)
            {
                attempt.Failure = "空响应";
                return attempt;
            }

            // 独立私有缓冲：严格按校验后的响应长度读取，绝不把半截竞速数据写给共享文件。
            if (response.StatusCode != 206)
            {
                attempt.Failure = "HTTP " + response.StatusCode + "（尾部竞速只接受206）";
                return attempt;
            }
            if (response.ContentRangeStart != start)
            {
                attempt.Failure = "Content-Range 起点不符：" + response.ContentRangeStart + "，期望 " + start;
                return attempt;
            }
            if (expectedTotal > 0 && response.ContentRangeTotal >= 0 && response.ContentRangeTotal != expectedTotal)
            {
                attempt.Failure = "Content-Range 总长不符：" + response.ContentRangeTotal + "，期望 " + expectedTotal;
                return attempt;
            }

            if (notFreshValidator(validatorValue, response, validator))
            {
                attempt.Failure = "候选响应的强校验标识与本次任务不一致";
                return attempt;
            }
            var guardRequest = CloneForCandidate(template, start, end);
            ChunkGuardResult guard = validator != null ? validator.GuardChunk(guardRequest, response) : ChunkGuardResult.Ok;
            if (guard != ChunkGuardResult.Ok)
            {
                attempt.Failure = "范围校验失败：" + guard;
                return attempt;
            }

            byte[] buffer = new byte[length];
            using (groupToken.Register(() => { try { response.Dispose(); } catch { } }))
            {
                int offset = 0;
                while (offset < length)
                {
                    groupToken.ThrowIfCancellationRequested();
                    int read = await response.Stream.ReadAsync(buffer, offset, length - offset, groupToken).ConfigureAwait(false);
                    if (read <= 0) break;
                    offset += read;
                    attempt.BytesRead = offset;
                }
                if (offset != length)
                {
                    attempt.Failure = "Range 提前结束：收到 " + offset + "/" + length + " 字节";
                    return attempt;
                }
                attempt.Data = buffer;
                return attempt;
            }
        }
        catch (OperationCanceledException)
        {
            attempt.Aborted = true;
            return attempt;
        }
        catch (ObjectDisposedException)
        {
            if (groupToken.IsCancellationRequested) { attempt.Aborted = true; return attempt; }
            attempt.Failure = "响应流被关闭";
            return attempt;
        }
        catch (Exception ex)
        {
            if (groupToken.IsCancellationRequested) { attempt.Aborted = true; return attempt; }
            attempt.Failure = ex.GetType().Name + ": " + ex.Message;
            return attempt;
        }
        finally
        {
            if (response != null)
            {
                try { response.Dispose(); } catch { }
            }
        }
    }

    private static bool notFreshValidator(string expected, ChunkResponse response, IContentValidator validator)
    {
        if (string.IsNullOrEmpty(expected) || validator == null) return false;
        string actual = null;
        try { actual = validator.Capture(response); } catch { }
        if (string.IsNullOrEmpty(actual)) return false; // 服务端回206但没有重复带回标识：由 If-Range + 精确长度兜底
        return !string.Equals(expected, actual, StringComparison.Ordinal);
    }
}

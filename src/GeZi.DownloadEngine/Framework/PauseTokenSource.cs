using System.Threading;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Framework;

public class PauseTokenSource
{
    private volatile TaskCompletionSource<bool> tcsPaused;
    private readonly object _gate = new object();
    private CancellationTokenSource _pauseIoSource = new CancellationTokenSource();

    public PauseToken Token => new PauseToken(this);
    public bool IsPaused => tcsPaused != null;

    /// <summary>
    /// P0：让在途的读循环也能被暂停立刻打断。每次暂停使用独立的 CTS；
    /// Resume 后旧 token 保持已取消，下一次暂停换新 token，不会把恢复后的读误取消。
    /// </summary>
    public CancellationToken PauseCancellation
    {
        get { lock (_gate) return _pauseIoSource.Token; }
    }

    public void Pause()
    {
        CancellationTokenSource toCancel = null;
        lock (_gate)
        {
            if (tcsPaused == null)
            {
                tcsPaused = new TaskCompletionSource<bool>();
                toCancel = _pauseIoSource;
                _pauseIoSource = new CancellationTokenSource();
            }
        }
        if (toCancel != null)
        {
            try { toCancel.Cancel(); } catch { }
        }
    }

    public void Resume()
    {
        TaskCompletionSource<bool> tcs;
        lock (_gate)
        {
            tcs = tcsPaused;
            tcsPaused = null;
        }
        if (tcs != null) tcs.TrySetResult(true);
    }

    internal Task WaitWhilePausedAsync()
    {
        TaskCompletionSource<bool> tcs;
        lock (_gate) tcs = tcsPaused;
        return tcs?.Task ?? Task.FromResult(true);
    }
}

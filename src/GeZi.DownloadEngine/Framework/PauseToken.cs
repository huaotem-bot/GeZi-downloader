using System.Threading;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Framework;

public struct PauseToken
{
    private readonly PauseTokenSource tokenSource;
    public bool IsPaused => tokenSource?.IsPaused == true;
    public CancellationToken PauseCancellation => tokenSource?.PauseCancellation ?? CancellationToken.None;

    internal PauseToken(PauseTokenSource source)
    {
        tokenSource = source;
    }

    public Task WaitWhilePausedAsync()
    {
        return IsPaused
            ? tokenSource.WaitWhilePausedAsync()
            : Task.FromResult(true);
    }
}

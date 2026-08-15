namespace BioQueueMonitor.Polling;

internal interface IAdvisoryLock : IAsyncDisposable
{
    Task<bool> TryAcquireAsync(CancellationToken cancellationToken);
}

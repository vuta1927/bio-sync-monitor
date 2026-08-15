using BioQueueMonitor.Configuration;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Ticks once a second, asking <see cref="NotificationBuffer"/> whether a flush is due
/// (live batch window / count threshold / forced), then hands any due batch to
/// <see cref="AlertDispatcher"/>. On shutdown it performs one bounded, cancellation-safe
/// forced drain so buffered notifications are not silently lost on a graceful stop.
/// </summary>
internal sealed partial class DispatcherWorker(
    NotificationBuffer buffer,
    AlertDispatcher dispatcher,
    AlertLifecycleCoordinator lifecycleCoordinator,
    IConfigSnapshotProvider config,
    TimeProvider timeProvider,
    ILogger<DispatcherWorker> logger) : BackgroundService
{
    private static readonly TimeSpan FlushTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(30);
    private const int CountFlushThreshold = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // startup reconciliation: firing alerts never notified (e.g. after a crash
        // mid-cycle) get queued once — never duplicated on a clean restart.
        await ReconcileUnnotifiedOnStartupAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await FlushIfDueAsync(force: false, stoppingToken);
            try
            {
                await Task.Delay(FlushTick, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        using var drainCts = new CancellationTokenSource(DrainTimeout);
        try
        {
            await FlushIfDueAsync(force: true, drainCts.Token);
        }
        catch (OperationCanceledException)
        {
            LogDrainTimedOut(logger);
        }
    }

    /// <summary>Internal (not private) so tests can drive the one-shot startup reconciliation
    /// deterministically instead of racing the BackgroundService start/stop cooperative
    /// scheduling timing.</summary>
    internal Task ReconcileUnnotifiedOnStartupAsync(CancellationToken cancellationToken) =>
        lifecycleCoordinator.ReconcileUnnotifiedOnStartupAsync(cancellationToken);

    /// <summary>Internal (not private) so tests can drive one flush pass deterministically
    /// instead of racing the BackgroundService start/stop cooperative-scheduling timing.</summary>
    internal async Task FlushIfDueAsync(bool force, CancellationToken cancellationToken)
    {
        var cfg = config.Get().Runtime;
        var batch = await buffer.SnapshotIfDueAsync(force, cfg.AlertBatchWindowSeconds, CountFlushThreshold, cancellationToken);
        if (batch.IsEmpty)
        {
            return;
        }

        try
        {
            await dispatcher.FlushBatchAsync(batch, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogFlushFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(0, LogLevel.Warning, "Dispatcher drain timed out during shutdown")]
    private static partial void LogDrainTimedOut(ILogger logger);

    [LoggerMessage(1, LogLevel.Error, "Notification flush failed unexpectedly. Error type: {ErrorType}")]
    private static partial void LogFlushFailed(ILogger logger, string errorType);
}

namespace BioQueueMonitor.Workers;

internal sealed partial class WorkerPlaceholder(ILogger<WorkerPlaceholder> logger) : BackgroundService
{
    [LoggerMessage(0, LogLevel.Information, "Monitor worker placeholder started")]
    private static partial void LogWorkerStarted(ILogger logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogWorkerStarted(logger);
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken).ConfigureAwait(false);
    }
}

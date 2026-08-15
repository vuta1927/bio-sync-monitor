using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Workers;

internal sealed partial class RetentionWorker(
    SnapshotRepository snapshots,
    QueueStateRepository queueStates,
    IOptions<SettingsOptions> settings,
    TimeProvider timeProvider,
    ILogger<RetentionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var days = settings.Value.SnapshotRetentionDays;
                var snapshotCount = await snapshots.DeleteOlderThanAsync(days, stoppingToken);
                var stateCount = await queueStates.DeleteAbsentSinceAsync(days, stoppingToken);
                LogCompleted(logger, snapshotCount, stateCount, days);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogFailure(logger, exception.GetType().Name);
            }

            try
            {
                await Task.Delay(Interval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    [LoggerMessage(0, LogLevel.Information, "Retention removed {Snapshots} snapshots and {States} stale queue states older than {Days} days")]
    private static partial void LogCompleted(ILogger logger, int snapshots, int states, int days);

    [LoggerMessage(1, LogLevel.Warning, "Retention cleanup failed; retrying next interval. Error type: {ErrorType}")]
    private static partial void LogFailure(ILogger logger, string errorType);
}

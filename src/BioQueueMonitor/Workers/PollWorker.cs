using BioQueueMonitor.Configuration;
using BioQueueMonitor.Polling;
using Npgsql;

namespace BioQueueMonitor.Workers;

internal sealed partial class PollWorker(
    PollCoordinator coordinator,
    IConfigSnapshotProvider config,
    TimeProvider timeProvider,
    ILogger<PollWorker> logger) : BackgroundService
{
    private static readonly TimeSpan LockRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ConnectionRetry = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                var outcome = await coordinator.RunScheduledAsync(stoppingToken);
                delay = outcome is null
                    ? LockRetry
                    : TimeSpan.FromSeconds(outcome.Poll.Config.Runtime.PollIntervalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (NpgsqlException exception)
            {
                LogConnectionFailure(logger, exception.GetType().Name);
                delay = ConnectionRetry;
            }
            catch (Exception exception)
            {
                LogCycleFailure(logger, exception.GetType().Name);
                delay = TimeSpan.FromSeconds(config.Get().Runtime.PollIntervalSeconds);
            }

            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    [LoggerMessage(0, LogLevel.Warning, "Poll lock connection failed; retrying. Error type: {ErrorType}")]
    private static partial void LogConnectionFailure(ILogger logger, string errorType);

    [LoggerMessage(1, LogLevel.Error, "Poll cycle failed outside the frozen poll boundary. Error type: {ErrorType}")]
    private static partial void LogCycleFailure(ILogger logger, string errorType);
}

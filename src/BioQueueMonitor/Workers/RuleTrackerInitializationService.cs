using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Workers;

internal sealed class RuleTrackerInitializationService(
    PollRunRepository pollRuns,
    ScrapeFailureTracker tracker) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var failures = await pollRuns.LeadingFailureCountAsync(50, cancellationToken);
        tracker.Initialize(failures);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

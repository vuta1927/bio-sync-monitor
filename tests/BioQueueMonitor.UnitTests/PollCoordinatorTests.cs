using BioQueueMonitor.Configuration;
using BioQueueMonitor.Polling;
using BioQueueMonitor.RabbitMq;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class PollCoordinatorTests
{
    [Fact]
    public async Task ManualTriggerReturnsNullWhileCycleIsInFlight()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<QueueSample>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var rabbit = new StubRabbitMqClient
        {
            ListQueues = (_, _) =>
            {
                entered.SetResult();
                return release.Task;
            },
        };
        var config = new StubConfigProvider(PollingTestFactory.Config(QuietConfig()));
        var advisoryLock = new StubAdvisoryLock();
        using var coordinator = new PollCoordinator(
            advisoryLock,
            config,
            PollingTestFactory.Cycle(rabbit, new StubPollPersistence()));

        var first = coordinator.TriggerManualAsync(TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var concurrent = await coordinator.TriggerManualAsync(TestContext.Current.CancellationToken);
        release.SetResult([]);
        var completed = await first;

        Assert.Null(concurrent);
        Assert.NotNull(completed);
        Assert.Equal(1, config.ReloadCount);
        Assert.Equal(1, advisoryLock.Attempts);
    }

    [Fact]
    public async Task ManualTriggerRequiresCrossInstanceLockBeforeReload()
    {
        var config = new StubConfigProvider(PollingTestFactory.Config(QuietConfig()));
        var advisoryLock = new StubAdvisoryLock(acquired: false);
        using var coordinator = new PollCoordinator(
            advisoryLock,
            config,
            PollingTestFactory.Cycle(new StubRabbitMqClient(), new StubPollPersistence()));

        var outcome = await coordinator.TriggerManualAsync(TestContext.Current.CancellationToken);

        Assert.Null(outcome);
        Assert.Equal(0, config.ReloadCount);
        Assert.Equal(1, advisoryLock.Attempts);
    }

    private static RuntimeConfig QuietConfig() => new()
    {
        RuleNoConsumerEnabled = false,
        RuleDlqEnabled = false,
        RuleScrapeFailEnabled = false,
        RuleHighBacklogEnabled = false,
    };
}

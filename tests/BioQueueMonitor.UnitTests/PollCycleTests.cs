using BioQueueMonitor.Configuration;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class PollCycleTests
{
    [Fact]
    public async Task PollOncePersistsOnlyFilteredSamples()
    {
        var rabbit = new StubRabbitMqClient
        {
            ListQueues = (_, _) => Task.FromResult<IReadOnlyList<QueueSample>>(
            [
                Sample("kept"),
                Sample("ignored"),
            ]),
        };
        var persistence = new StubPollPersistence();
        var cycle = PollingTestFactory.Cycle(rabbit, persistence);
        var runtime = QuietConfig() with
        {
            AutoDiscover = false,
            IncludePatterns = ["kept"],
            DlqPatterns = ["kept"],
        };

        var outcome = await cycle.ExecuteAsync(
            PollingTestFactory.Config(runtime),
            TestContext.Current.CancellationToken);

        Assert.True(outcome.Poll.Ok);
        Assert.Equal(1, outcome.Poll.ExcludedCount);
        var persisted = Assert.Single(Assert.IsAssignableFrom<IEnumerable<Data.Repositories.QueueSampleRow>>(
            persistence.Persisted));
        Assert.Equal("kept", persisted.Queue);
        Assert.True(persisted.IsDlq);
    }

    [Fact]
    public async Task PollFailureRecordsRunAndFreezesQueueRules()
    {
        var rabbit = new StubRabbitMqClient
        {
            ListQueues = (_, _) => throw new InvalidOperationException(
                "password=secret rabbit unavailable"),
        };
        var persistence = new StubPollPersistence();
        var cycle = PollingTestFactory.Cycle(rabbit, persistence);
        var runtime = QuietConfig() with
        {
            RuleScrapeFailEnabled = true,
            RuleScrapeFailAfter = 1,
        };

        var outcome = await cycle.ExecuteAsync(
            PollingTestFactory.Config(runtime),
            TestContext.Current.CancellationToken);

        Assert.False(outcome.Poll.Ok);
        Assert.Equal(1, outcome.Poll.ConsecutiveFailures);
        Assert.Equal(1, persistence.FailureWrites);
        Assert.DoesNotContain("secret", persistence.FailureError, StringComparison.Ordinal);
        Assert.True(outcome.Evaluation.Frozen);
        Assert.Single(outcome.Evaluation.Conditions);
    }

    [Fact]
    public async Task SuccessResetsLocalFailureCounter()
    {
        var attempt = 0;
        var rabbit = new StubRabbitMqClient
        {
            ListQueues = (_, _) => ++attempt == 1
                ? throw new InvalidOperationException("temporary")
                : Task.FromResult<IReadOnlyList<QueueSample>>([]),
        };
        var persistence = new StubPollPersistence();
        var cycle = PollingTestFactory.Cycle(rabbit, persistence);
        var config = PollingTestFactory.Config(QuietConfig());

        var failed = await cycle.ExecuteAsync(config, TestContext.Current.CancellationToken);
        var succeeded = await cycle.ExecuteAsync(config, TestContext.Current.CancellationToken);

        Assert.Equal(1, failed.Poll.ConsecutiveFailures);
        Assert.True(succeeded.Poll.Ok);
        Assert.Equal(0, succeeded.Poll.ConsecutiveFailures);
    }

    [Fact]
    public async Task CancellationDoesNotWriteFailureRun()
    {
        var rabbit = new StubRabbitMqClient
        {
            ListQueues = (_, token) => Task.FromCanceled<IReadOnlyList<QueueSample>>(token),
        };
        var persistence = new StubPollPersistence();
        var cycle = PollingTestFactory.Cycle(rabbit, persistence);
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cycle.ExecuteAsync(PollingTestFactory.Config(QuietConfig()), source.Token));
        Assert.Equal(0, persistence.FailureWrites);
    }

    private static RuntimeConfig QuietConfig() => new()
    {
        RuleNoConsumerEnabled = false,
        RuleDlqEnabled = false,
        RuleScrapeFailEnabled = false,
        RuleHighBacklogEnabled = false,
    };

    private static QueueSample Sample(string name) =>
        new("/", name, 1, 1, 0, 0, 0, 0, 0, 1);
}

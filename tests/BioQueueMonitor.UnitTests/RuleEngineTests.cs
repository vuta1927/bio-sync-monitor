using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class RuleEngineTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public async Task FailedPollFreezesQueueRulesAsync()
    {
        var (engine, writer) = CreateEngine();
        var result = await engine.EvaluateAsync(
            Input(false, error: "boom"), [], TestContext.Current.CancellationToken);
        Assert.True(result.Frozen);
        Assert.Empty(result.Conditions);
        Assert.Empty(writer.Inserted);
    }

    [Fact]
    public async Task ConsecutiveFailuresFireAtThresholdAsync()
    {
        var (engine, _) = CreateEngine();
        var config = new RuntimeConfig { RuleScrapeFailAfter = 2 };
        await engine.EvaluateAsync(
            Input(false, config, error: "down"), [], TestContext.Current.CancellationToken);
        var result = await engine.EvaluateAsync(
            Input(false, config, error: "down"), [], TestContext.Current.CancellationToken);
        Assert.True(result.Frozen);
        Assert.Equal(ScrapeFailureTracker.RuleName, Assert.Single(result.Conditions).Rule);
    }

    [Fact]
    public async Task GloballyDisabledRuleIsSkippedAsync()
    {
        var (engine, _) = CreateEngine();
        var config = new RuntimeConfig { RuleNoConsumerEnabled = false };
        var result = await engine.EvaluateAsync(
            Input(true, config, [RuleTestData.Sample(ready: 100)]),
            [],
            TestContext.Current.CancellationToken);
        Assert.Empty(result.Conditions);
    }

    [Fact]
    public async Task NoConsumerRuleFiresWhenEnabledAsync()
    {
        var (engine, _) = CreateEngine();
        var result = await engine.EvaluateAsync(
            Input(true, samples: [RuleTestData.Sample(ready: 5)]),
            [],
            TestContext.Current.CancellationToken);
        Assert.Equal(NoConsumerRule.Name, Assert.Single(result.Conditions).Rule);
    }

    [Fact]
    public async Task HighBacklogIsDisabledByDefaultAsync()
    {
        var (engine, _) = CreateEngine();
        var result = await engine.EvaluateAsync(
            Input(true, samples: [RuleTestData.Sample(ready: 999999, consumers: 1)]),
            [],
            TestContext.Current.CancellationToken);
        Assert.Empty(result.Conditions);
    }

    [Fact]
    public async Task ThresholdChangesApplyOnNextCycleAsync()
    {
        var (engine, _) = CreateEngine();
        var samples = new[] { RuleTestData.Sample(ready: 5) };
        var loose = new RuntimeConfig { RuleNoConsumerMinReady = 10 };
        var strict = new RuntimeConfig { RuleNoConsumerMinReady = 1 };
        Assert.Empty((await engine.EvaluateAsync(
            Input(true, loose, samples), [], TestContext.Current.CancellationToken)).Conditions);
        Assert.Single((await engine.EvaluateAsync(
            Input(true, strict, samples), [], TestContext.Current.CancellationToken)).Conditions);
    }

    [Fact]
    public async Task DlqGrowthPersistsEventsAsync()
    {
        var (engine, writer) = CreateEngine();
        var previous = new Dictionary<QueueStateKey, PreviousQueueStateRow>
        {
            [new("/", "dlq")] = RuleTestData.Previous(0, 1)
        };
        var samples = new[]
        {
            RuleTestData.Sample("/", "dlq", 2, publishTotal: 3, isDlq: true)
        };
        var result = await engine.EvaluateAsync(
            Input(true, samples: samples, previous: previous),
            [],
            TestContext.Current.CancellationToken);
        Assert.Single(result.DlqEvents);
        Assert.Equal(2, Assert.Single(writer.Inserted).Delta);
    }

    [Fact]
    public async Task DisabledQueueOverrideSuppressesEveryConditionAsync()
    {
        var (engine, _) = CreateEngine();
        var sample = RuleTestData.Sample(name: "ops.heartbeat", ready: 5);
        var overrides = new[]
        {
            RuleTestData.Override(1, pattern: "ops.heartbeat", enabled: false)
        };
        var result = await engine.EvaluateAsync(
            Input(true, samples: [sample]), overrides, TestContext.Current.CancellationToken);
        Assert.Empty(result.Conditions);
    }

    [Fact]
    public async Task CancellationStopsBeforePersistenceAsync()
    {
        var (engine, writer) = CreateEngine();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            engine.EvaluateAsync(Input(true), [], cancellation.Token));
        Assert.Empty(writer.Inserted);
    }

    private static (RuleEngine Engine, FakeDlqEventWriter Writer) CreateEngine()
    {
        var writer = new FakeDlqEventWriter();
        return (new RuleEngine(writer, new ScrapeFailureTracker()), writer);
    }

    private static RuleEvaluationInput Input(
        bool success,
        RuntimeConfig? runtime = null,
        IReadOnlyList<QueueSample>? samples = null,
        IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow>? previous = null,
        string? error = null) =>
        new(
            success,
            Now,
            RuleTestData.Config(runtime),
            samples ?? [],
            previous ?? new Dictionary<QueueStateKey, PreviousQueueStateRow>(),
            error);

    private sealed class FakeDlqEventWriter : IDlqEventWriter
    {
        public List<DlqEventRow> Inserted { get; } = [];

        public Task WriteAsync(
            IReadOnlyCollection<DlqEventRow> events,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Inserted.AddRange(events);
            return Task.CompletedTask;
        }
    }
}

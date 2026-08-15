using System.Collections.Immutable;
using System.Text.Json;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class NoConsumerRuleTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void ZeroConsumersAndZeroReadyDoesNotFire() =>
        Assert.Empty(Evaluate(RuleTestData.Sample(consumers: 0, ready: 0)));

    [Fact]
    public void ZeroConsumersWithBacklogFires()
    {
        var condition = Assert.Single(Evaluate(RuleTestData.Sample(consumers: 0, ready: 5)));
        Assert.Equal(NoConsumerRule.Name, condition.Rule);
        Assert.Equal(5L, condition.Annotations["messages_ready"]);
    }

    [Fact]
    public void ConsumerSuppressesCondition() =>
        Assert.Empty(Evaluate(RuleTestData.Sample(consumers: 1, ready: 999)));

    [Fact]
    public void DlqIsExcluded() =>
        Assert.Empty(Evaluate(RuleTestData.Sample(consumers: 0, ready: 100, isDlq: true)));

    [Fact]
    public void DisabledOverrideSuppressesCondition() =>
        Assert.Empty(NoConsumerRule.Evaluate(
            [RuleTestData.Sample(consumers: 0, ready: 5)],
            _ => null,
            Now,
            TestContext.Current.CancellationToken));

    [Fact]
    public void MinimumReadyIsInclusive()
    {
        Assert.Empty(Evaluate(RuleTestData.Sample(ready: 9), minReady: 10));
        Assert.Single(Evaluate(RuleTestData.Sample(ready: 10), minReady: 10));
    }

    [Fact]
    public void DedupKeyPreservesVhostAndQueue() =>
        Assert.Equal(
            "no_consumer_backlog:/etc:orders",
            Assert.Single(Evaluate(RuleTestData.Sample("/etc", "orders", ready: 1))).DedupKey);

    private static IReadOnlyList<Condition> Evaluate(QueueSample sample, int minReady = 1) =>
        NoConsumerRule.Evaluate([sample], _ => RuleTestData.Parameters(("min_ready", minReady)), Now);
}

internal static class RuleTestData
{
    public static QueueSample Sample(
        string vhost = "/",
        string name = "demo",
        long messages = 0,
        long ready = 0,
        int consumers = 0,
        long? publishTotal = null,
        bool isDlq = false) =>
        new(vhost, name, messages, ready, 0, consumers, 0, 0, 0, publishTotal, isDlq);

    public static PreviousQueueStateRow Previous(
        long messages = 0,
        long? publishTotal = null,
        bool isDlq = true) =>
        new(DateTimeOffset.UtcNow, messages, 0, 0, 0, publishTotal, isDlq);

    public static RuleParameters Parameters(params (string Name, int Value)[] values) =>
        RuleParameters.FromInts(values);

    public static OverrideRow Override(
        long id,
        string? vhost = null,
        string pattern = "*",
        string? rule = null,
        bool enabled = true,
        string parameters = "{}") =>
        new(id, vhost, pattern, rule, enabled, parameters, null, DateTimeOffset.UtcNow, null);

    public static EffectiveConfig Config(RuntimeConfig? runtime = null) =>
        new(runtime ?? new RuntimeConfig(), 1, "db");

    public static RuleParameters ParametersWithString(string name, string value)
    {
        var element = JsonSerializer.SerializeToElement(value);
        return new RuleParameters(
            true,
            ImmutableDictionary<string, JsonElement>.Empty.Add(name, element));
    }
}

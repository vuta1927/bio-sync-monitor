using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class DlqGrowthRuleTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void FirstSightingOnlyEstablishesBaseline() =>
        AssertEmpty(previousMap: new Dictionary<QueueStateKey, PreviousQueueStateRow>());

    [Fact]
    public void PublishCounterIncreaseEmitsEvent()
    {
        var (conditions, events) = Evaluate(3, 13, RuleTestData.Previous(0, 10));
        var item = Assert.Single(events);
        Assert.Equal(3, item.Delta);
        Assert.Equal("publish_counter", item.DetectMethod);
        Assert.Single(conditions);
    }

    [Fact]
    public void PublishCounterResetDoesNotEmit() =>
        AssertEmpty(1, 2, RuleTestData.Previous(1, 500));

    [Fact]
    public void EqualPublishCounterDoesNotEmit() =>
        AssertEmpty(0, 10, RuleTestData.Previous(0, 10));

    [Fact]
    public void MissingCounterFallsBackToDepthDelta()
    {
        var item = Assert.Single(Evaluate(5, null, RuleTestData.Previous(2)).Events);
        Assert.Equal(3, item.Delta);
        Assert.Equal("depth_delta", item.DetectMethod);
    }

    [Fact]
    public void NonPositiveDepthDeltaDoesNotEmit() =>
        AssertEmpty(5, null, RuleTestData.Previous(5));

    [Fact]
    public void MinimumDeltaSuppressesEventAndCondition() =>
        AssertEmpty(1, 11, RuleTestData.Previous(0, 10), minDelta: 2);

    [Fact]
    public void NonDlqIsIgnored()
    {
        var (conditions, events) = DlqGrowthRule.Evaluate(
            [RuleTestData.Sample(name: "orders", messages: 5, publishTotal: 15)],
            new Dictionary<QueueStateKey, PreviousQueueStateRow>
            {
                [new("/", "orders")] = RuleTestData.Previous(0, 10, false)
            },
            _ => RuleTestData.Parameters(("min_delta", 1)),
            Now,
            TestContext.Current.CancellationToken);
        Assert.Empty(events);
        Assert.Empty(conditions);
    }

    [Fact]
    public void DisabledOverrideSuppressesEvent() =>
        AssertEmpty(parametersFor: _ => null);

    [Fact]
    public void MultipleArrivalsCollapseIntoOneFullDeltaEvent()
    {
        var item = Assert.Single(Evaluate(3, 103, RuleTestData.Previous(0, 100)).Events);
        Assert.Equal(3, item.Delta);
    }

    private static (IReadOnlyList<Condition> Conditions, IReadOnlyList<DlqEventRow> Events) Evaluate(
        long messages = 5,
        long? publishTotal = 5,
        PreviousQueueStateRow? previous = null,
        int minDelta = 1,
        Func<QueueSample, RuleParameters?>? parametersFor = null)
    {
        var prior = new Dictionary<QueueStateKey, PreviousQueueStateRow>();
        if (previous is not null) prior[new("/", "dlq")] = previous;
        return DlqGrowthRule.Evaluate(
            [RuleTestData.Sample(name: "dlq", messages: messages, publishTotal: publishTotal, isDlq: true)],
            prior,
            parametersFor ?? (_ => RuleTestData.Parameters(("min_delta", minDelta))),
            Now);
    }

    private static void AssertEmpty(
        long messages = 5,
        long? publishTotal = 5,
        PreviousQueueStateRow? previous = null,
        int minDelta = 1,
        Func<QueueSample, RuleParameters?>? parametersFor = null,
        IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow>? previousMap = null)
    {
        var (conditions, events) = previousMap is null
            ? Evaluate(messages, publishTotal, previous, minDelta, parametersFor)
            : DlqGrowthRule.Evaluate(
                [RuleTestData.Sample(
                    name: "dlq",
                    messages: messages,
                    publishTotal: publishTotal,
                    isDlq: true)],
                previousMap,
                parametersFor ?? (_ => RuleTestData.Parameters(("min_delta", minDelta))),
                Now);
        Assert.Empty(conditions);
        Assert.Empty(events);
    }
}

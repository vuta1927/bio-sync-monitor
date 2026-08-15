using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class HighBacklogRuleTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void DisabledOverrideProducesNothing() =>
        Assert.Empty(HighBacklogRule.Evaluate(
            [RuleTestData.Sample(ready: 99999)],
            _ => null,
            Now,
            TestContext.Current.CancellationToken));

    [Fact]
    public void OverThresholdFiresEvenWithConsumers()
    {
        var condition = Assert.Single(Evaluate(6000, 5000, consumers: 3));
        Assert.Equal(HighBacklogRule.Name, condition.Rule);
        Assert.Equal(5000, condition.Annotations["threshold"]);
    }

    [Fact]
    public void AtOrUnderThresholdDoesNotFire()
    {
        Assert.Empty(Evaluate(5000, 5000));
        Assert.Empty(Evaluate(4999, 5000));
    }

    [Fact]
    public void DlqIsExcluded() => Assert.Empty(HighBacklogRule.Evaluate(
        [RuleTestData.Sample(ready: 999999, isDlq: true)],
        _ => RuleTestData.Parameters(("threshold", 5000)),
        Now,
        TestContext.Current.CancellationToken));

    private static IReadOnlyList<Condition> Evaluate(long ready, int threshold, int consumers = 0) =>
        HighBacklogRule.Evaluate(
            [RuleTestData.Sample(ready: ready, consumers: consumers)],
            _ => RuleTestData.Parameters(("threshold", threshold)),
            Now);
}

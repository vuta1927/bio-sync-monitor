using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class OverrideResolverTests
{
    private static readonly RuleParameters Global =
        RuleTestData.Parameters(("min_ready", 1), ("for_minutes", 10));

    [Fact]
    public void NoOverrideReturnsGlobalThresholds()
    {
        var result = OverrideResolver.Build([]).Resolve("/", "orders", "rule", Global);
        Assert.NotNull(result);
        Assert.Same(Global, result);
        Assert.False(result.OverrideApplied);
    }

    [Fact]
    public void DisabledOverrideReturnsNull()
    {
        var resolver = OverrideResolver.Build(
            [RuleTestData.Override(1, pattern: "ops.heartbeat", enabled: false)]);
        Assert.Null(resolver.Resolve("/", "ops.heartbeat", NoConsumerRule.Name, Global));
    }

    [Fact]
    public void ParametersMergeOntoGlobals()
    {
        var resolver = OverrideResolver.Build(
            [RuleTestData.Override(
                1,
                pattern: "etc.transaction.sync",
                rule: NoConsumerRule.Name,
                parameters: "{\"for_minutes\":2}")]);
        var result = resolver.Resolve("/", "etc.transaction.sync", NoConsumerRule.Name, Global);
        Assert.NotNull(result);
        Assert.Equal(1, result.GetInt("min_ready", -1));
        Assert.Equal(2, result.GetInt("for_minutes", -1));
        Assert.True(result.OverrideApplied);
    }

    [Fact]
    public void ExactPatternBeatsGlob()
    {
        var resolver = OverrideResolver.Build(
        [
            RuleTestData.Override(1, pattern: "ops.*", parameters: "{\"tag\":\"glob\"}"),
            RuleTestData.Override(2, pattern: "ops.heartbeat", enabled: false)
        ]);
        Assert.Null(resolver.Resolve("/", "ops.heartbeat", "any_rule", Global));
    }

    [Fact]
    public void LongerGlobBeatsShorterGlob()
    {
        var resolver = OverrideResolver.Build(
        [
            RuleTestData.Override(1, pattern: "etc.*", parameters: "{\"tag\":\"short\"}"),
            RuleTestData.Override(
                2, pattern: "etc.transaction.*", parameters: "{\"tag\":\"long\"}")
        ]);
        var result = resolver.Resolve("/", "etc.transaction.sync", "r", Global);
        Assert.Equal("long", result!.Thresholds["tag"].GetString());
    }

    [Fact]
    public void RuleSpecificBeatsAllRules()
    {
        var resolver = OverrideResolver.Build(
        [
            RuleTestData.Override(1, pattern: "orders", parameters: "{\"tag\":\"all\"}"),
            RuleTestData.Override(
                2,
                pattern: "orders",
                rule: NoConsumerRule.Name,
                parameters: "{\"tag\":\"specific\"}")
        ]);
        Assert.Equal(
            "specific",
            resolver.Resolve("/", "orders", NoConsumerRule.Name, Global)!
                .Thresholds["tag"].GetString());
        Assert.Equal(
            "all",
            resolver.Resolve("/", "orders", DlqGrowthRule.Name, Global)!
                .Thresholds["tag"].GetString());
    }

    [Fact]
    public void VhostScopesOverride()
    {
        var resolver = OverrideResolver.Build(
            [RuleTestData.Override(1, "/billing", "orders", enabled: false)]);
        Assert.Null(resolver.Resolve("/billing", "orders", "r", Global));
        Assert.NotNull(resolver.Resolve("/etc", "orders", "r", Global));
    }

    [Fact]
    public void OverlappingPatternsAreInputOrderIndependent()
    {
        var overrides = new[]
        {
            RuleTestData.Override(1, pattern: "ops.*", parameters: "{\"tag\":\"glob\"}"),
            RuleTestData.Override(2, pattern: "ops.heartbeat", parameters: "{\"tag\":\"exact\"}"),
            RuleTestData.Override(
                3,
                pattern: "ops.heartbeat",
                rule: NoConsumerRule.Name,
                parameters: "{\"tag\":\"rule-exact\"}")
        };
        var results = new HashSet<string?>();
        var random = new Random(17);
        for (var index = 0; index < 20; index++)
        {
            var shuffled = overrides.OrderBy(_ => random.Next()).ToArray();
            var result = OverrideResolver.Build(shuffled)
                .Resolve("/", "ops.heartbeat", NoConsumerRule.Name, Global);
            results.Add(result!.Thresholds["tag"].GetString());
        }

        Assert.Equal(["rule-exact"], results);
    }
}

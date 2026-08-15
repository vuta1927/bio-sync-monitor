using System.Collections.Immutable;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.RabbitMq;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class QueueSelectorTests
{
    [Fact]
    public void IncludeGlobAndExcludeWins()
    {
        var result = QueueSelector.Select(
            [Sample("etc.orders"), Sample("amq.gen-abc"), Sample("other.queue")],
            Config(["etc.*"], ["amq.*"]));

        Assert.Equal(["etc.orders"], result.Selected.Select(item => item.Name));
        Assert.Equal(2, result.ExcludedCount);
    }

    [Fact]
    public void ExcludeBeatsInclude()
    {
        var result = QueueSelector.Select([Sample("etc.tmp")], Config(["etc.*"], ["*.tmp"]));

        Assert.Empty(result.Selected);
        Assert.Equal(1, result.ExcludedCount);
    }

    [Fact]
    public void DlqPatternsFlagSelectedSamplesImmutably()
    {
        var input = new[] { Sample("etc.orders"), Sample("etc.orders.dlq"), Sample("etc.x-dlq") };
        var result = QueueSelector.Select(input, Config(["*"], []));

        Assert.Equal([false, true, true], result.Selected.Select(item => item.IsDlq));
        Assert.All(input, item => Assert.False(item.IsDlq));
    }

    [Fact]
    public void ExactModeDoesNotInterpretPatternsOrApplyExclusions()
    {
        var config = Config(["etc.orders", "etc.*"], ["etc.orders"]) with { AutoDiscover = false };
        var result = QueueSelector.Select(
            [Sample("etc.orders"), Sample("etc.orders.dlq"), Sample("etc.other")],
            config);

        Assert.Equal(["etc.orders"], result.Selected.Select(item => item.Name));
        Assert.Equal(2, result.ExcludedCount);
    }

    [Fact]
    public void MatchingIsCaseSensitive()
    {
        var result = QueueSelector.Select([Sample("ETC.orders")], Config(["etc.*"], []));

        Assert.Empty(result.Selected);
    }

    [Theory]
    [InlineData("queue-a", "queue-?", true)]
    [InlineData("queue-a", "queue-[abc]", true)]
    [InlineData("queue-d", "queue-[!abc]", true)]
    [InlineData("queue-a", "queue-[!abc]", false)]
    [InlineData("queue-7", "queue-[0-9]", true)]
    [InlineData("queue-[", "queue-[", true)]
    public void GlobMatcherSupportsFnmatchCharacterSyntax(string value, string pattern, bool expected)
    {
        Assert.Equal(expected, GlobMatcher.IsMatch(value, pattern));
    }

    private static QueueSample Sample(string name) =>
        new("/", name, 0, 0, 0, 0, 0, 0, 0, null);

    private static RuntimeConfig Config(ImmutableArray<string> include, ImmutableArray<string> exclude) =>
        new() { IncludePatterns = include, ExcludePatterns = exclude };
}

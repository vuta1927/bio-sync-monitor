using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class ScrapeFailureTrackerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void BelowThresholdDoesNotFire()
    {
        var tracker = new ScrapeFailureTracker();
        tracker.RecordFailure();
        tracker.RecordFailure();
        Assert.Empty(tracker.Evaluate(3, Now, "boom"));
    }

    [Fact]
    public void AtThresholdFires()
    {
        var tracker = new ScrapeFailureTracker();
        tracker.RecordFailure();
        tracker.RecordFailure();
        tracker.RecordFailure();
        var condition = Assert.Single(tracker.Evaluate(3, Now, "boom"));
        Assert.Equal(3, condition.Annotations["consecutive"]);
    }

    [Fact]
    public void SuccessResetsCounter()
    {
        var tracker = new ScrapeFailureTracker(5);
        tracker.RecordSuccess();
        Assert.Empty(tracker.Evaluate(1, Now, null));
    }

    [Fact]
    public void SeededCounterSurvivesRestart()
    {
        var tracker = new ScrapeFailureTracker();
        tracker.Initialize(4);
        var condition = Assert.Single(tracker.Evaluate(3, Now, "still down"));
        Assert.Equal(4, condition.Annotations["consecutive"]);
    }

    [Fact]
    public void LastErrorIsBounded()
    {
        var condition = Assert.Single(
            new ScrapeFailureTracker(1).Evaluate(1, Now, new string('x', 1000)));
        Assert.Equal(500, Assert.IsType<string>(condition.Annotations["last_error"]).Length);
    }
}

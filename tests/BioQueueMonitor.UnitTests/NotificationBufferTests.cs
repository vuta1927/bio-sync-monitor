using BioQueueMonitor.Alerts;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>NotificationBuffer: enqueue/overflow/snapshot-due semantics, independent of the dispatch loop's own timing.</summary>
public sealed class NotificationBufferTests
{
    [Fact]
    public async Task EnqueueBeyondMaxSizeDropsOldestAndCountsIt()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        var notes = Enumerable.Range(1, NotificationBuffer.MaxSize + 4)
            .Select(i => AlertsTestFactory.MakeNotification(i))
            .ToArray();

        await buffer.EnqueueAsync(notes, TestContext.Current.CancellationToken);

        Assert.Equal(NotificationBuffer.MaxSize, buffer.Count);
        Assert.Equal(4, buffer.DroppedCount);
        Assert.Equal(notes[^1].Alert.Id, buffer.Last!.Alert.Id);
    }

    [Fact]
    public async Task SnapshotNotDueBelowWindowAndCountThreshold()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        await buffer.EnqueueAsync([AlertsTestFactory.MakeNotification(1)], TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(10));
        var batch = await buffer.SnapshotIfDueAsync(
            force: false, batchWindowSeconds: 60, countThreshold: 20, TestContext.Current.CancellationToken);

        Assert.Empty(batch);
        Assert.Equal(1, buffer.Count); // not cleared
    }

    [Fact]
    public async Task SnapshotDueOnceWindowElapsedClearsBuffer()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        await buffer.EnqueueAsync(
            [AlertsTestFactory.MakeNotification(1), AlertsTestFactory.MakeNotification(2)],
            TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(61));
        var batch = await buffer.SnapshotIfDueAsync(
            force: false, batchWindowSeconds: 60, countThreshold: 20, TestContext.Current.CancellationToken);

        Assert.Equal(2, batch.Length);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public async Task SnapshotDueWhenCountThresholdReachedEvenInsideWindow()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        var notes = Enumerable.Range(1, 20).Select(i => AlertsTestFactory.MakeNotification(i)).ToArray();
        await buffer.EnqueueAsync(notes, TestContext.Current.CancellationToken);

        var batch = await buffer.SnapshotIfDueAsync(
            force: false, batchWindowSeconds: 300, countThreshold: 20, TestContext.Current.CancellationToken);

        Assert.Equal(20, batch.Length);
    }

    [Fact]
    public async Task ForcedSnapshotFlushesRegardlessOfAgeOrCount()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        await buffer.EnqueueAsync([AlertsTestFactory.MakeNotification(1)], TestContext.Current.CancellationToken);

        var batch = await buffer.SnapshotIfDueAsync(
            force: true, batchWindowSeconds: 300, countThreshold: 20, TestContext.Current.CancellationToken);

        Assert.Single(batch);
    }

    [Fact]
    public async Task EmptyBufferNeverDue()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        var batch = await buffer.SnapshotIfDueAsync(
            force: true, batchWindowSeconds: 0, countThreshold: 0, TestContext.Current.CancellationToken);
        Assert.Empty(batch);
    }
}

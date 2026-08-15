using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>
/// DispatcherWorker: tick-based flush timing and shutdown drain. Python's dispatcher tests
/// only exercise the flush/retry core directly (via <c>_maybe_flush</c>/<c>_flush_batch</c>,
/// covered by <see cref="AlertDispatcherTests"/> here); this file covers the timing-loop
/// wrapper itself per phase 04 step 6 ("restart, partial failure, overflow, cancellation and
/// drain tests"). <c>FlushIfDueAsync</c> is driven directly (not via StartAsync/StopAsync)
/// so assertions don't race the BackgroundService's cooperative task scheduling.
/// </summary>
public sealed class DispatcherWorkerTests
{
    private static (DispatcherWorker Worker, NotificationBuffer Buffer, FakeAlertChannel Channel, FakeTimeProvider Time, FakeAlertPersistence AlertRepo)
        Build(RuntimeConfig? runtime = null)
    {
        var time = new FakeTimeProvider();
        var buffer = new NotificationBuffer(time);
        var config = new MutableConfigProvider(
            runtime ?? new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1", AlertBatchWindowSeconds = 5 });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel();
        var dispatcher = new AlertDispatcher(
            config, alertRepo, audit, _ => new Dictionary<string, IAlertChannel> { ["telegram"] = channel },
            new Dictionary<string, RateLimiter>(), time, "Asia/Ho_Chi_Minh", NullLogger<AlertDispatcher>.Instance,
            (_, _) => Task.CompletedTask);
        var coordinator = new AlertLifecycleCoordinator(alertRepo, buffer);
        var worker = new DispatcherWorker(buffer, dispatcher, coordinator, config, time, NullLogger<DispatcherWorker>.Instance);
        return (worker, buffer, channel, time, alertRepo);
    }

    [Fact]
    public async Task NonForcedFlushLeavesBufferedNotificationUntouchedBeforeWindowElapses()
    {
        var (worker, buffer, channel, _, _) = Build();
        await buffer.EnqueueAsync([AlertsTestFactory.MakeNotification(1)], TestContext.Current.CancellationToken);

        await worker.FlushIfDueAsync(force: false, TestContext.Current.CancellationToken);

        Assert.Empty(channel.SentTexts);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public async Task ForcedFlushDrainsBufferedNotificationRegardlessOfWindow()
    {
        var (worker, buffer, channel, _, _) = Build();
        await buffer.EnqueueAsync([AlertsTestFactory.MakeNotification(1)], TestContext.Current.CancellationToken);

        // window (5s) never elapsed and count threshold never reached, so only a forced
        // shutdown drain should flush this single buffered notification.
        await worker.FlushIfDueAsync(force: true, TestContext.Current.CancellationToken);

        Assert.Single(channel.SentTexts);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public async Task ForcedFlushOnEmptyBufferIsANoOp()
    {
        var (worker, _, channel, _, _) = Build();

        await worker.FlushIfDueAsync(force: true, TestContext.Current.CancellationToken);

        Assert.Empty(channel.SentTexts);
    }

    [Fact]
    public async Task TickFlushesOnceBatchWindowElapses()
    {
        var (worker, buffer, channel, time, _) = Build();
        await buffer.EnqueueAsync([AlertsTestFactory.MakeNotification(1)], TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(6)); // past the 5s window configured in Build()
        await worker.FlushIfDueAsync(force: false, TestContext.Current.CancellationToken);

        Assert.Single(channel.SentTexts);
    }

    [Fact]
    public async Task StartAsyncThenStopAsyncCompletesWithoutHangingOrThrowing()
    {
        var (worker, buffer, _, _, _) = Build();
        await buffer.EnqueueAsync([AlertsTestFactory.MakeNotification(1)], TestContext.Current.CancellationToken);

        // Bounded, cancellation-safe: this must not hang past the test's own timeout even
        // though the buffer still holds an undelivered notification when stop is requested.
        await worker.StartAsync(TestContext.Current.CancellationToken);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task StartupReconciliationQueuesFiringAlertsThatWereNeverNotifiedBeforeCrash()
    {
        var (worker, buffer, _, _, alertRepo) = Build();
        var unnotified = AlertsTestFactory.MakeAlertRow(1) with { State = "firing", LastNotifiedAt = null };
        alertRepo.Rows[1] = unnotified;

        // ExecuteAsync runs this once at startup, before the tick loop — mirrors Python's
        // one-shot "firing_unnotified()" step in main.py that ran once before
        // run_forever() started, so a crash mid-cycle never leaves an operator unpaged.
        await worker.ReconcileUnnotifiedOnStartupAsync(TestContext.Current.CancellationToken);

        var due = await buffer.SnapshotIfDueAsync(true, 0, 0, TestContext.Current.CancellationToken);
        var notification = Assert.Single(due);
        Assert.Equal(1, notification.Alert.Id);
        Assert.Equal(NotificationKind.Firing, notification.Kind);
    }

    [Fact]
    public async Task StartupReconciliationIsANoOpWhenNothingIsUnnotified()
    {
        var (worker, buffer, _, _, _) = Build();

        await worker.ReconcileUnnotifiedOnStartupAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, buffer.Count);
    }
}

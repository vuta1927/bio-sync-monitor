using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>
/// AlertDispatcher: batching via NotificationBuffer, retry/failure persistence, overflow,
/// live config re-read (batch window, telegram_enabled, alert_send_resolved). Ported 1:1
/// from tests/test_dispatcher_batching.py (split across NotificationBuffer + AlertDispatcher
/// here, matching this port's "NotificationBuffer separates enqueue/snapshot from
/// DispatcherWorker timing" architecture note).
/// </summary>
public sealed class AlertDispatcherTests
{
    private static Notification MakeFiring(long id) => AlertsTestFactory.MakeNotification(id);

    private static AlertDispatcher BuildDispatcher(
        MutableConfigProvider config,
        FakeAlertPersistence alertRepo,
        FakeNotificationAudit audit,
        IReadOnlyDictionary<string, IAlertChannel> channels,
        out FakeTimeProvider time)
    {
        time = new FakeTimeProvider();
        return new AlertDispatcher(
            config, alertRepo, audit, _ => channels, new Dictionary<string, RateLimiter>(),
            time, "Asia/Ho_Chi_Minh", NullLogger<AlertDispatcher>.Instance, (_, _) => Task.CompletedTask);
    }

    private static void Seed(FakeAlertPersistence repo, params Notification[] notes)
    {
        foreach (var note in notes)
        {
            repo.Rows[note.Alert.Id!.Value] = note.Alert;
        }
    }

    [Fact]
    public async Task FiveNotificationsInsideWindowProduceOneSend()
    {
        var config = new MutableConfigProvider(
            new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1", AlertBatchWindowSeconds = 60 });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel();
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out var time);
        using var buffer = new NotificationBuffer(time);

        var notes = Enumerable.Range(1, 5).Select(i => MakeFiring(i)).ToArray();
        Seed(alertRepo, notes);
        await buffer.EnqueueAsync(notes, TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(10)); // well within the 60s window, count(5) < 20 too => not due yet
        var notDue = await buffer.SnapshotIfDueAsync(false, 60, 20, TestContext.Current.CancellationToken);
        Assert.Empty(notDue);

        time.Advance(TimeSpan.FromSeconds(51)); // total 61s: window elapsed
        var due = await buffer.SnapshotIfDueAsync(false, 60, 20, TestContext.Current.CancellationToken);
        await dispatcher.FlushBatchAsync(due, TestContext.Current.CancellationToken);

        Assert.Single(channel.SentTexts); // one message for all 5
    }

    [Fact]
    public async Task SendFailureLeavesLastNotifiedAtUnchanged()
    {
        var config = new MutableConfigProvider(new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1" });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel(failTimes: 99);
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out _);

        var note = MakeFiring(1);
        Seed(alertRepo, note);

        await dispatcher.FlushBatchAsync([note], TestContext.Current.CancellationToken);

        Assert.Equal("failed", audit.Rows[^1].Status);
        Assert.Null(alertRepo.Rows[1].LastNotifiedAt);
        Assert.Equal(0, alertRepo.Rows[1].NotifyCount);
    }

    [Fact]
    public async Task TransientFailureRecoversWithinRetries()
    {
        var config = new MutableConfigProvider(new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1" });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel(failTimes: 2);
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out _);

        var note = MakeFiring(1);
        Seed(alertRepo, note);

        await dispatcher.FlushBatchAsync([note], TestContext.Current.CancellationToken);

        Assert.Single(channel.SentTexts);
        Assert.Equal("sent", audit.Rows[^1].Status);
        Assert.NotNull(alertRepo.Rows[1].LastNotifiedAt);
    }

    [Fact]
    public async Task OverflowDropsOldestWithCounter()
    {
        var time = new FakeTimeProvider();
        using var buffer = new NotificationBuffer(time);
        var notes = Enumerable.Range(1, NotificationBuffer.MaxSize + 4).Select(i => MakeFiring(i)).ToArray();

        await buffer.EnqueueAsync(notes, TestContext.Current.CancellationToken);

        Assert.Equal(NotificationBuffer.MaxSize, buffer.Count);
        Assert.Equal(4, buffer.DroppedCount);
        Assert.Equal(notes[^1].Alert.Id, buffer.Last!.Alert.Id); // oldest dropped, most recent kept
    }

    [Fact]
    public async Task BatchWindowShortenedMidBufferFlushesSooner()
    {
        var config = new MutableConfigProvider(
            new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1", AlertBatchWindowSeconds = 300 });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel();
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out var time);
        using var buffer = new NotificationBuffer(time);

        var note = MakeFiring(1);
        Seed(alertRepo, note);
        await buffer.EnqueueAsync([note], TestContext.Current.CancellationToken); // enqueued at t=0

        time.Advance(TimeSpan.FromSeconds(2)); // age=2s, still well under the 300s window
        Assert.Empty(await buffer.SnapshotIfDueAsync(false, config.Get().Runtime.AlertBatchWindowSeconds, 20, TestContext.Current.CancellationToken));

        // operator shortens the window via the Config screen
        config.Set(new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1", AlertBatchWindowSeconds = 5 });
        time.Advance(TimeSpan.FromSeconds(1)); // age=3s, still under the NEW 5s window => not yet due
        Assert.Empty(await buffer.SnapshotIfDueAsync(false, config.Get().Runtime.AlertBatchWindowSeconds, 20, TestContext.Current.CancellationToken));

        time.Advance(TimeSpan.FromSeconds(3)); // age=6s, now past the shortened window
        var due = await buffer.SnapshotIfDueAsync(false, config.Get().Runtime.AlertBatchWindowSeconds, 20, TestContext.Current.CancellationToken);
        Assert.Single(due);
        await dispatcher.FlushBatchAsync(due, TestContext.Current.CancellationToken);
        Assert.Single(channel.SentTexts);
    }

    [Fact]
    public async Task TelegramDisabledSkipsSendWithoutCrashing()
    {
        var config = new MutableConfigProvider(new RuntimeConfig { TelegramEnabled = false, TelegramChatId = "c1" });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel();
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out _);

        var note = MakeFiring(1);
        Seed(alertRepo, note);

        await dispatcher.FlushBatchAsync([note], TestContext.Current.CancellationToken);

        Assert.Empty(channel.SentTexts);
        Assert.Empty(audit.Rows);
        Assert.Null(alertRepo.Rows[1].LastNotifiedAt);
    }

    [Fact]
    public async Task SendResolvedFalseDropsResolvedNotifications()
    {
        var config = new MutableConfigProvider(
            new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "c1", AlertSendResolved = false });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel();
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out _);

        var resolvedNote = AlertsTestFactory.MakeNotification(1, NotificationKind.Resolved);
        Seed(alertRepo, resolvedNote);

        await dispatcher.FlushBatchAsync([resolvedNote], TestContext.Current.CancellationToken);

        Assert.Empty(channel.SentTexts);
        Assert.Empty(audit.Rows);
    }

    [Fact]
    public async Task LiveChatIdUsedNotStaleConstructionValue()
    {
        var config = new MutableConfigProvider(new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "old-chat" });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var channel = new FakeAlertChannel();
        var dispatcher = BuildDispatcher(config, alertRepo, audit, new Dictionary<string, IAlertChannel> { ["telegram"] = channel }, out _);
        config.Set(new RuntimeConfig { TelegramEnabled = true, TelegramChatId = "new-chat" });

        var note = MakeFiring(1);
        Seed(alertRepo, note);

        await dispatcher.FlushBatchAsync([note], TestContext.Current.CancellationToken);

        Assert.Equal("new-chat", channel.Targets[^1]);
    }

    [Fact]
    public async Task OneChannelFailingDoesNotBlockTheOtherDelivering()
    {
        var config = new MutableConfigProvider(new RuntimeConfig
        {
            TelegramEnabled = true,
            TelegramChatId = "c1",
            SmtpEnabled = true,
            SmtpRecipients = ["ops@example.com"],
        });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var telegram = new FakeAlertChannel("telegram");
        var smtp = new FakeAlertChannel("smtp", failTimes: 99);
        var dispatcher = BuildDispatcher(
            config, alertRepo, audit,
            new Dictionary<string, IAlertChannel> { ["telegram"] = telegram, ["smtp"] = smtp }, out _);

        var note = MakeFiring(1);
        Seed(alertRepo, note);

        await dispatcher.FlushBatchAsync([note], TestContext.Current.CancellationToken);

        Assert.Single(telegram.SentTexts);
        Assert.Empty(smtp.SentTexts);
        var statuses = audit.Rows.ToDictionary(row => row.Channel, row => row.Status, StringComparer.Ordinal);
        Assert.Equal(new Dictionary<string, string> { ["telegram"] = "sent", ["smtp"] = "failed" }, statuses);
        Assert.NotNull(alertRepo.Rows[1].LastNotifiedAt); // >=1 channel succeeded => touch fires
    }

    [Fact]
    public async Task BothChannelsFailingLeavesLastNotifiedAtUnchanged()
    {
        var config = new MutableConfigProvider(new RuntimeConfig
        {
            TelegramEnabled = true,
            TelegramChatId = "c1",
            SmtpEnabled = true,
            SmtpRecipients = ["ops@example.com"],
        });
        var alertRepo = new FakeAlertPersistence();
        var audit = new FakeNotificationAudit();
        var telegram = new FakeAlertChannel("telegram", failTimes: 99);
        var smtp = new FakeAlertChannel("smtp", failTimes: 99);
        var dispatcher = BuildDispatcher(
            config, alertRepo, audit,
            new Dictionary<string, IAlertChannel> { ["telegram"] = telegram, ["smtp"] = smtp }, out _);

        var note = MakeFiring(1);
        Seed(alertRepo, note);

        await dispatcher.FlushBatchAsync([note], TestContext.Current.CancellationToken);

        var statuses = audit.Rows.ToDictionary(row => row.Channel, row => row.Status, StringComparer.Ordinal);
        Assert.Equal(new Dictionary<string, string> { ["telegram"] = "failed", ["smtp"] = "failed" }, statuses);
        Assert.Null(alertRepo.Rows[1].LastNotifiedAt);
    }
}

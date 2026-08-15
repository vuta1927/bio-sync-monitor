using BioQueueMonitor.Alerts;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>TestSender: cooldown, empty-target validation, success/failure recording. Ported 1:1 from tests/test_test_sender.py.</summary>
public sealed class TestSenderTests
{
    [Fact]
    public async Task SuccessfulSendRecordsKindTest()
    {
        var time = new FakeTimeProvider();
        var audit = new FakeNotificationAudit();
        var sender = new TestSender(audit, time);
        var channel = new FakeAlertChannel();

        var result = await sender.SendTestAsync(
            "telegram", channel, "chat-123", null, "admin", TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal([(TestSender.TestMessage, "chat-123")], channel.SentTexts.Zip(channel.Targets));
        Assert.Equal("test", audit.Rows[0].Kind);
        Assert.Equal("sent", audit.Rows[0].Status);
    }

    [Fact]
    public async Task EmptyTargetRejectedBeforeAnySend()
    {
        var audit = new FakeNotificationAudit();
        var sender = new TestSender(audit, new FakeTimeProvider());
        var channel = new FakeAlertChannel();

        var result = await sender.SendTestAsync(
            "telegram", channel, string.Empty, null, "admin", TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Empty(channel.SentTexts); // no HTTP call attempted
        Assert.Equal("failed", audit.Rows[0].Status);
    }

    [Fact]
    public async Task FailureRecordedAsFailed()
    {
        var audit = new FakeNotificationAudit();
        var sender = new TestSender(audit, new FakeTimeProvider());
        var channel = new FakeAlertChannel(failTimes: int.MaxValue);

        var result = await sender.SendTestAsync(
            "telegram", channel, "chat-123", null, "admin", TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Equal("failed", audit.Rows[0].Status);
        Assert.Contains("transient", audit.Rows[0].Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondCallWithinCooldownThrows()
    {
        var time = new FakeTimeProvider();
        var audit = new FakeNotificationAudit();
        var sender = new TestSender(audit, time);
        var channel = new FakeAlertChannel();

        await sender.SendTestAsync("telegram", channel, "chat-123", null, "admin", TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(10)); // within 30s cooldown

        await Assert.ThrowsAsync<TestSendCooldownException>(() =>
            sender.SendTestAsync("telegram", channel, "chat-123", null, "admin", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CooldownClearsAfter30Seconds()
    {
        var time = new FakeTimeProvider();
        var audit = new FakeNotificationAudit();
        var sender = new TestSender(audit, time);
        var channel = new FakeAlertChannel();

        await sender.SendTestAsync("telegram", channel, "chat-123", null, "admin", TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(31));
        var result = await sender.SendTestAsync(
            "telegram", channel, "chat-123", null, "admin", TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
    }

    [Fact]
    public async Task CooldownIsPerChannel()
    {
        var time = new FakeTimeProvider();
        var audit = new FakeNotificationAudit();
        var sender = new TestSender(audit, time);
        var telegram = new FakeAlertChannel("telegram");
        var smtp = new FakeAlertChannel("smtp");

        await sender.SendTestAsync("telegram", telegram, "chat-123", null, "admin", TestContext.Current.CancellationToken);
        // a different channel is not affected by telegram's cooldown
        var result = await sender.SendTestAsync(
            "smtp", smtp, "a@b.vn", null, "admin", TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
    }
}

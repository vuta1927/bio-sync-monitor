using BioQueueMonitor.Alerts.Channels;

namespace BioQueueMonitor.Alerts;

internal sealed record TestSendResult(bool Ok, int LatencyMs, string? Error);

/// <summary>Raised when a test send is attempted before the per-channel cooldown elapses.</summary>
internal sealed class TestSendCooldownException(string message) : Exception(message);

/// <summary>
/// Immediate delivery, bypasses batching, per-channel cooldown. Used by the Config screen's
/// "gửi tin thử" button — must accept an UNSAVED target (chat id typed but not yet saved) so
/// operators validate before saving.
/// </summary>
internal sealed class TestSender(INotificationAudit notificationAudit, TimeProvider timeProvider)
{
    public const string TestMessage = "🧪 [bio-queue-monitor] Tin nhắn thử — cấu hình đang hoạt động đúng.";
    private const int CooldownSeconds = 30;

    private readonly Dictionary<string, DateTimeOffset> lastAttempt = new(StringComparer.Ordinal);

    public async Task<TestSendResult> SendTestAsync(
        string channelName,
        IAlertChannel channel,
        string? targetOverride,
        RateLimiter? rateLimiter,
        string actor,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (lastAttempt.TryGetValue(channelName, out var last) && (now - last).TotalSeconds < CooldownSeconds)
        {
            throw new TestSendCooldownException($"{channelName}: đang trong thời gian chờ, thử lại sau");
        }

        lastAttempt[channelName] = now;

        if (string.IsNullOrEmpty(targetOverride))
        {
            var emptyTargetResult = new TestSendResult(false, 0, "target chưa được cấu hình");
            await RecordAsync(channelName, emptyTargetResult, actor, cancellationToken);
            return emptyTargetResult;
        }

        if (rateLimiter is not null)
        {
            await rateLimiter.AcquireAsync(cancellationToken);
        }

        var start = timeProvider.GetTimestamp();
        TestSendResult result;
        try
        {
            await channel.SendAsync(TestMessage, targetOverride, cancellationToken);
            result = new TestSendResult(true, ElapsedMs(start), null);
        }
        catch (ChannelSendError exception)
        {
            result = new TestSendResult(false, ElapsedMs(start), Truncate(exception.Message, 500));
        }

        await RecordAsync(channelName, result, actor, cancellationToken);
        return result;
    }

    private int ElapsedMs(long start) => (int)timeProvider.GetElapsedTime(start).TotalMilliseconds;

    private Task RecordAsync(
        string channelName, TestSendResult result, string actor, CancellationToken cancellationToken) =>
        notificationAudit.InsertAsync(
            timeProvider.GetUtcNow(), channelName, "test", [], result.Ok ? "sent" : "failed",
            result.Error, Truncate($"test send by {actor}", 500), cancellationToken);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}

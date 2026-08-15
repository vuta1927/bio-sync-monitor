using System.Collections.Immutable;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Renders and sends one already-snapshotted batch of notifications across every enabled
/// channel, owning the generic retry/audit/touch semantics shared by all channels.
///
/// Anti-spam knobs (batch window, repeat interval, send-resolved, chat id/recipients) are
/// re-read from <see cref="IConfigSnapshotProvider"/> on every flush — never captured once
/// at construction — so a Config-screen save applies without restart. Channel instances
/// themselves are rebuilt from the same live config via <paramref name="channelFactory"/>
/// (host/port/from for SMTP included) rather than held as long-lived singletons with
/// constructor-baked values, for the same reason.
/// </summary>
internal sealed partial class AlertDispatcher(
    IConfigSnapshotProvider configProvider,
    IAlertPersistence alertRepository,
    INotificationAudit notificationAudit,
    Func<RuntimeConfig, IReadOnlyDictionary<string, IAlertChannel>> channelFactory,
    IReadOnlyDictionary<string, RateLimiter> rateLimiters,
    TimeProvider timeProvider,
    string displayTimeZoneId,
    ILogger<AlertDispatcher> logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private static readonly ImmutableArray<TimeSpan?> RetryBackoffs =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(9), null];

    private readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? ((span, ct) => Task.Delay(span, ct));

    /// <summary>Sends one flushed batch. Returns the number of notifications actually dispatched (post-filter).</summary>
    public async Task<int> FlushBatchAsync(ImmutableArray<Notification> batch, CancellationToken cancellationToken)
    {
        if (batch.IsEmpty)
        {
            return 0;
        }

        var cfg = configProvider.Get().Runtime;
        // applied live: a UI toggle flipped mid-buffer takes effect on this flush
        var filtered = batch.Where(n => n.Kind != NotificationKind.Resolved || cfg.AlertSendResolved).ToImmutableArray();
        if (filtered.IsEmpty)
        {
            return 0;
        }

        var now = timeProvider.GetUtcNow();
        var texts = MessageFormatter.Render(filtered, now, cfg.AlertRepeatIntervalMinutes, displayTimeZoneId);
        var alertIds = filtered.Select(RequirePersistedId).ToImmutableArray();

        var channels = channelFactory(cfg);
        var enabled = channels.Where(kv => ChannelEnabled(kv.Key, cfg)).ToImmutableArray();
        if (enabled.IsEmpty)
        {
            return filtered.Length;
        }

        // Concurrent across channels so a slow/failing channel (e.g. an SMTP relay timing
        // out) never delays or blocks another channel's delivery. Each channel task
        // swallows its own unexpected exceptions so Task.WhenAll never fails fast.
        var results = await Task.WhenAll(enabled.Select(kv =>
            SendAllTextsSafeAsync(kv.Key, kv.Value, texts, alertIds, TargetFor(kv.Key, cfg), now, cancellationToken)));

        if (results.Any(succeeded => succeeded))
        {
            await alertRepository.TouchNotifiedAsync(alertIds, now, cancellationToken);
        }

        return filtered.Length;
    }

    private async Task<bool> SendAllTextsSafeAsync(
        string channelName,
        IAlertChannel channel,
        ImmutableArray<string> texts,
        ImmutableArray<long> alertIds,
        string? target,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            return await SendAllTextsAsync(channelName, channel, texts, alertIds, target, now, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogChannelRaisedUnexpectedly(logger, channelName, exception.GetType().Name);
            return false;
        }
    }

    private async Task<bool> SendAllTextsAsync(
        string channelName,
        IAlertChannel channel,
        ImmutableArray<string> texts,
        ImmutableArray<long> alertIds,
        string? target,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var channelOk = true;
        foreach (var text in texts)
        {
            var sent = await SendOneAsync(channelName, channel, text, alertIds, target, now, cancellationToken);
            channelOk = channelOk && sent;
        }

        return channelOk;
    }

    private async Task<bool> SendOneAsync(
        string channelName,
        IAlertChannel channel,
        string text,
        ImmutableArray<long> alertIds,
        string? target,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        rateLimiters.TryGetValue(channelName, out var limiter);
        string? lastError = null;

        for (var attempt = 0; attempt < RetryBackoffs.Length; attempt++)
        {
            if (limiter is not null)
            {
                await limiter.AcquireAsync(cancellationToken);
            }

            try
            {
                await channel.SendAsync(text, target, cancellationToken);
                await notificationAudit.InsertAsync(
                    now, channelName, "batch", alertIds, "sent", null, Truncate(text, 500), cancellationToken);
                return true;
            }
            catch (ChannelSendError exception)
            {
                lastError = exception.Message;
                LogSendAttemptFailed(logger, channelName, attempt + 1, exception.GetType().Name);
                if (RetryBackoffs[attempt] is { } backoff)
                {
                    await delay(backoff, cancellationToken);
                }
            }
        }

        await notificationAudit.InsertAsync(
            now, channelName, "batch", alertIds, "failed", Truncate(lastError ?? string.Empty, 500),
            Truncate(text, 500), cancellationToken);
        return false;
    }

    private static long RequirePersistedId(Notification notification) =>
        notification.Alert.Id ?? throw new InvalidOperationException(
            "notification alert must carry a persisted id before it reaches the dispatcher");

    private static string? TargetFor(string channelName, RuntimeConfig cfg) => channelName switch
    {
        "telegram" => string.IsNullOrEmpty(cfg.TelegramChatId) ? null : cfg.TelegramChatId,
        "smtp" => cfg.SmtpRecipients.Length > 0 ? string.Join(", ", cfg.SmtpRecipients) : null,
        _ => null,
    };

    private static bool ChannelEnabled(string channelName, RuntimeConfig cfg) => channelName switch
    {
        "telegram" => cfg.TelegramEnabled,
        "smtp" => cfg.SmtpEnabled,
        _ => true,
    };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    [LoggerMessage(0, LogLevel.Warning, "{Channel} send attempt {Attempt} failed: {ErrorType}")]
    private static partial void LogSendAttemptFailed(ILogger logger, string channel, int attempt, string errorType);

    [LoggerMessage(1, LogLevel.Error, "channel {Channel} raised unexpectedly during flush: {ErrorType}")]
    private static partial void LogChannelRaisedUnexpectedly(ILogger logger, string channel, string errorType);
}

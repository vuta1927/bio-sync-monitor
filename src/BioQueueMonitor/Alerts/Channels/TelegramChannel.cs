using System.Text.Json;

namespace BioQueueMonitor.Alerts.Channels;

/// <summary>
/// Telegram Bot API channel: POST /bot{token}/sendMessage.
///
/// Only the protocol-specific 429/retry_after handling lives here (one retry). The
/// generic 1s/3s/9s transient-failure retry is <c>AlertDispatcher</c>'s job — shared
/// across channels, not duplicated per-channel.
/// </summary>
internal sealed class TelegramChannel(
    string botToken,
    string defaultChatId,
    TelegramBotApiClient client,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IAlertChannel
{
    private readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? ((span, ct) => Task.Delay(span, ct));

    public string Name => "telegram";

    public async Task SendAsync(string text, string? targetOverride, CancellationToken cancellationToken)
    {
        var chatId = targetOverride ?? defaultChatId;
        if (string.IsNullOrEmpty(chatId))
        {
            throw new ChannelSendError(null, "no telegram chat id configured");
        }

        for (var attempt = 0; attempt < 2; attempt++) // one retry, specifically for 429's retry_after
        {
            var result = await client.SendMessageAsync(botToken, chatId, text, cancellationToken);
            if (result.StatusCode == 429 && attempt == 0)
            {
                await delay(TimeSpan.FromSeconds(RetryAfterSeconds(result.Body)), cancellationToken);
                continue;
            }

            if (!result.IsSuccess)
            {
                throw new ChannelSendError(result.StatusCode, Truncate(result.Body, 200));
            }

            return;
        }

        throw new ChannelSendError(429, "rate limited after honoring retry_after");
    }

    private static double RetryAfterSeconds(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("parameters", out var parameters) &&
                parameters.TryGetProperty("retry_after", out var retryAfter) &&
                retryAfter.TryGetDouble(out var seconds))
            {
                return seconds;
            }
        }
        catch (JsonException)
        {
            // malformed body — fall through to the default backoff below
        }

        return 1.0;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}

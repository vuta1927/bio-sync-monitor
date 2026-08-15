using System.Net.Http.Json;

namespace BioQueueMonitor.Alerts.Channels;

/// <summary>Raw sendMessage result: status + body, no interpretation. TelegramChannel decides what it means.</summary>
internal readonly record struct TelegramSendResult(int StatusCode, string Body, bool IsSuccess);

/// <summary>
/// Thin typed HTTP client for the Telegram Bot API's sendMessage endpoint. Mirrors the
/// GET-only <c>RabbitMqManagementClient</c> pattern: constructor takes an <see cref="HttpClient"/>
/// (base address preset by the DI registration), this class only knows how to shape one request.
/// The bot token is never logged here or anywhere downstream.
/// </summary>
internal sealed class TelegramBotApiClient(HttpClient httpClient)
{
    public async Task<TelegramSendResult> SendMessageAsync(
        string botToken,
        string chatId,
        string text,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/bot{botToken}/sendMessage")
        {
            Content = JsonContent.Create(new
            {
                chat_id = chatId,
                text,
                parse_mode = "HTML",
                disable_web_page_preview = true,
            }),
        };

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            throw new ChannelSendError(null, $"{exception.GetType().Name}: {exception.Message}");
        }
        catch (OperationCanceledException exception)
        {
            throw new ChannelSendError(null, $"{exception.GetType().Name}: request timed out");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new TelegramSendResult((int)response.StatusCode, body, response.IsSuccessStatusCode);
        }
    }
}

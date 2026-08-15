using System.Net;
using System.Text.Json;

namespace BioQueueMonitor.RabbitMq;

internal sealed class RabbitMqManagementClient(HttpClient httpClient) : IRabbitMqManagementClient
{
    internal const int PageSize = 500;
    internal const string Columns =
        "name,vhost,messages,messages_ready,messages_unacknowledged,consumers," +
        "message_stats.publish,message_stats.publish_details.rate," +
        "message_stats.deliver_get_details.rate,message_stats.ack_details.rate";

    public async Task<RabbitMqOverview> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var payload = await GetJsonAsync("/api/overview", cancellationToken);
        return ManagementPayloadParser.ParseOverview(payload);
    }

    public async Task<IReadOnlyList<string>> ListVhostsAsync(CancellationToken cancellationToken)
    {
        var payload = await GetJsonAsync("/api/vhosts?columns=name", cancellationToken);
        return ManagementPayloadParser.ParseVhosts(payload);
    }

    public async Task<IReadOnlyList<QueueSample>> ListQueuesAsync(
        string? vhost,
        CancellationToken cancellationToken)
    {
        var path = vhost is null ? "/api/queues" : $"/api/queues/{Uri.EscapeDataString(vhost)}";
        var queues = new List<QueueSample>();
        for (var page = 1; ; page++)
        {
            var query = $"columns={Uri.EscapeDataString(Columns)}&page={page}&page_size={PageSize}";
            var payload = await GetJsonAsync($"{path}?{query}", cancellationToken);
            var parsed = ManagementPayloadParser.ParseQueuePage(payload);
            queues.AddRange(parsed.Items);
            if (parsed.IsBareList || page >= parsed.PageCount) break;
        }
        return queues;
    }

    private async Task<JsonElement> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(request, cancellationToken);
        var body = await ReadBodyAsync(response, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new ManagementApiException(
                ManagementApiErrorKind.Http,
                401,
                "authentication failed - check credentials and the monitoring user tag");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new ManagementApiException(
                ManagementApiErrorKind.Http,
                (int)response.StatusCode,
                SafeBody(body));
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ManagementApiException(
                ManagementApiErrorKind.Parse,
                (int)response.StatusCode,
                "response was not valid JSON");
        }
    }

    private static async Task<string> ReadBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            throw RequestError(exception);
        }
        catch (IOException exception)
        {
            throw RequestError(exception);
        }
        catch (OperationCanceledException)
        {
            throw new ManagementApiException(ManagementApiErrorKind.Request, 0, "request timed out");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            throw RequestError(exception);
        }
        catch (OperationCanceledException)
        {
            throw new ManagementApiException(ManagementApiErrorKind.Request, 0, "request timed out");
        }
    }

    private static ManagementApiException RequestError(Exception exception) =>
        new(ManagementApiErrorKind.Request, 0, $"request failed: {exception.GetType().Name}");

    private static string SafeBody(string body)
    {
        var bounded = body.Length <= 200 ? body : body[..200];
        return bounded.Replace('\r', ' ').Replace('\n', ' ');
    }
}

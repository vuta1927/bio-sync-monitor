using System.Text.Json.Serialization;
using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Web.Api;

/// <summary>GET /api/queues — ported from `api_queues()` in `app/web/routes_api.py`.</summary>
internal static class QueueEndpoints
{
    public static RouteGroupBuilder MapQueueEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/queues", GetQueuesAsync);
        return group;
    }

    private static async Task<IResult> GetQueuesAsync(
        QueueStateRepository repository,
        CancellationToken cancellationToken)
    {
        var rows = await repository.ListCurrentAsync(cancellationToken);
        var items = rows.Select(ToItem).ToArray();
        return TypedResults.Json(new QueuesResponse(items));
    }

    private static QueueResponseItem ToItem(CurrentQueueRow row) => new(
        row.Vhost,
        row.Queue,
        row.LastTs,
        row.Messages,
        row.MessagesReady,
        row.MessagesUnacked,
        row.Consumers,
        row.PublishRate,
        row.DeliverRate,
        row.AckRate,
        row.IsDlq,
        NoConsumerBacklog: !row.IsDlq && row.Consumers == 0 && row.MessagesReady > 0);
}

internal sealed record QueuesResponse(
    [property: JsonPropertyName("queues")] IReadOnlyList<QueueResponseItem> Queues);

internal sealed record QueueResponseItem(
    [property: JsonPropertyName("vhost")] string Vhost,
    [property: JsonPropertyName("queue")] string Queue,
    [property: JsonPropertyName("last_ts")] DateTimeOffset LastTs,
    [property: JsonPropertyName("messages")] long Messages,
    [property: JsonPropertyName("messages_ready")] long MessagesReady,
    [property: JsonPropertyName("messages_unacked")] long MessagesUnacked,
    [property: JsonPropertyName("consumers")] int Consumers,
    [property: JsonPropertyName("publish_rate")] double PublishRate,
    [property: JsonPropertyName("deliver_rate")] double DeliverRate,
    [property: JsonPropertyName("ack_rate")] double AckRate,
    [property: JsonPropertyName("is_dlq")] bool IsDlq,
    [property: JsonPropertyName("no_consumer_backlog")] bool NoConsumerBacklog);

using System.Text.Json.Serialization;
using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Web.Api;

/// <summary>GET /api/dlq-events — ported from `api_dlq_events()` in `app/web/routes_api.py`.</summary>
internal static class DlqEventEndpoints
{
    public static RouteGroupBuilder MapDlqEventEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/dlq-events", GetDlqEventsAsync);
        return group;
    }

    private static async Task<IResult> GetDlqEventsAsync(
        DlqEventRepository repository,
        string? queue,
        int days = 14,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        days = QueryClamp.Clamp(days, 1, 90);
        limit = QueryClamp.Clamp(limit, 1, 500);
        offset = Math.Max(0, offset);

        var events = await repository.ListFilteredAsync(queue, days, limit, offset, cancellationToken);
        var total = await repository.CountFilteredAsync(queue, days, cancellationToken);
        var daily = await repository.DailyCountsAsync(days, cancellationToken);

        return TypedResults.Json(new DlqEventsResponse(
            [.. events.Select(ToItem)],
            total,
            [.. daily.Select(ToDailyItem)]));
    }

    private static DlqEventResponseItem ToItem(DlqEventRow row) => new(
        row.Ts, row.Vhost, row.Queue, row.Delta, row.TotalMessages, row.DetectMethod);

    private static DlqDailyCountResponseItem ToDailyItem(DlqDailyCountRow row) => new(
        row.Day, row.TotalDelta, row.Events);
}

internal sealed record DlqEventsResponse(
    [property: JsonPropertyName("events")] IReadOnlyList<DlqEventResponseItem> Events,
    [property: JsonPropertyName("total")] long Total,
    [property: JsonPropertyName("daily_counts")] IReadOnlyList<DlqDailyCountResponseItem> DailyCounts);

internal sealed record DlqEventResponseItem(
    [property: JsonPropertyName("ts")] DateTimeOffset Ts,
    [property: JsonPropertyName("vhost")] string Vhost,
    [property: JsonPropertyName("queue")] string Queue,
    [property: JsonPropertyName("delta")] long Delta,
    [property: JsonPropertyName("total_messages")] long TotalMessages,
    [property: JsonPropertyName("detect_method")] string DetectMethod);

internal sealed record DlqDailyCountResponseItem(
    [property: JsonPropertyName("day")] DateTimeOffset Day,
    [property: JsonPropertyName("total_delta")] decimal TotalDelta,
    [property: JsonPropertyName("events")] long Events);

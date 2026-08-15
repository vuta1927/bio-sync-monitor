using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Web.Api;

/// <summary>GET /api/alerts — ported from `api_alerts()` / `_alert_json()` in `app/web/routes_api.py`.</summary>
internal static class AlertEndpoints
{
    public static RouteGroupBuilder MapAlertEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/alerts", GetAlertsAsync);
        return group;
    }

    private static async Task<IResult> GetAlertsAsync(
        AlertRepository repository,
        string? state,
        string? rule,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        limit = QueryClamp.Clamp(limit, 1, 500);
        offset = Math.Max(0, offset);

        var rows = await repository.ListFilteredAsync(state, rule, limit, offset, cancellationToken);
        var total = await repository.CountFilteredAsync(state, rule, cancellationToken);
        return TypedResults.Json(new AlertsResponse([.. rows.Select(ToItem)], total));
    }

    private static AlertResponseItem ToItem(AlertRow row)
    {
        long? durationS = null;
        if (row.StartedAt is { } startedAt)
        {
            var end = row.ResolvedAt ?? row.LastSeen;
            durationS = Math.Max(0, (long)(end - startedAt).TotalSeconds);
        }

        var annotations = JsonNode.Parse(row.AnnotationsJson);
        return new AlertResponseItem(
            row.Id,
            row.DedupKey,
            row.Rule,
            row.Vhost,
            row.Queue,
            row.State,
            row.Severity,
            row.FirstSeen,
            row.StartedAt,
            row.LastSeen,
            row.ResolvedAt,
            row.LastNotifiedAt,
            row.NotifyCount,
            row.EventTotal,
            annotations,
            durationS);
    }
}

internal sealed record AlertsResponse(
    [property: JsonPropertyName("alerts")] IReadOnlyList<AlertResponseItem> Alerts,
    [property: JsonPropertyName("total")] long Total);

internal sealed record AlertResponseItem(
    [property: JsonPropertyName("id")] long? Id,
    [property: JsonPropertyName("dedup_key")] string DedupKey,
    [property: JsonPropertyName("rule")] string Rule,
    [property: JsonPropertyName("vhost")] string? Vhost,
    [property: JsonPropertyName("queue")] string? Queue,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("first_seen")] DateTimeOffset FirstSeen,
    [property: JsonPropertyName("started_at")] DateTimeOffset? StartedAt,
    [property: JsonPropertyName("last_seen")] DateTimeOffset LastSeen,
    [property: JsonPropertyName("resolved_at")] DateTimeOffset? ResolvedAt,
    [property: JsonPropertyName("last_notified_at")] DateTimeOffset? LastNotifiedAt,
    [property: JsonPropertyName("notify_count")] int NotifyCount,
    [property: JsonPropertyName("event_total")] long EventTotal,
    [property: JsonPropertyName("annotations")] JsonNode? Annotations,
    [property: JsonPropertyName("duration_s")] long? DurationS);

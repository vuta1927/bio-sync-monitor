using System.Text.Json.Serialization;
using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Web.Api;

/// <summary>GET /api/notifications — ported from `api_notifications()` in `app/web/routes_api.py`.</summary>
internal static class NotificationEndpoints
{
    public static RouteGroupBuilder MapNotificationEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/notifications", GetNotificationsAsync);
        return group;
    }

    private static async Task<IResult> GetNotificationsAsync(
        NotificationRepository repository,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        limit = QueryClamp.Clamp(limit, 1, 500);
        var rows = await repository.ListRecentAsync(limit, cancellationToken);
        return TypedResults.Json(new NotificationsResponse([.. rows.Select(ToItem)]));
    }

    private static NotificationResponseItem ToItem(NotificationRow row) => new(
        row.Ts, row.Channel, row.Kind, row.AlertIds, row.Status, row.Error, row.Preview);
}

internal sealed record NotificationsResponse(
    [property: JsonPropertyName("notifications")] IReadOnlyList<NotificationResponseItem> Notifications);

internal sealed record NotificationResponseItem(
    [property: JsonPropertyName("ts")] DateTimeOffset Ts,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("alert_ids")] long[] AlertIds,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("preview")] string? Preview);

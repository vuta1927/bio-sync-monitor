using System.Text.Json.Serialization;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// GET /api/reports/* — ported from the `api_reports_*` handlers in `app/web/routes_api.py`.
/// Day/week bucketing happens in SQL against `SettingsOptions.DisplayTimezone` (a fixed
/// deployment setting, not part of the hot-reloadable runtime config).
/// </summary>
internal static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/reports/daily", GetDailyAsync);
        group.MapGet("/reports/weekly", GetWeeklyAsync);
        group.MapGet("/reports/top-queues", GetTopQueuesAsync);
        group.MapGet("/reports/firing-minutes", GetFiringMinutesAsync);
        return group;
    }

    private static async Task<IResult> GetDailyAsync(
        ReportRepository repository,
        IOptions<SettingsOptions> settingsOptions,
        int days = 30,
        CancellationToken cancellationToken = default)
    {
        days = QueryClamp.Clamp(days, 1, 90);
        var rows = await repository.DailySummaryAsync(
            days, settingsOptions.Value.DisplayTimezone, cancellationToken);
        return TypedResults.Json(new DailySummaryResponse([.. rows.Select(ToItem)]));
    }

    private static async Task<IResult> GetWeeklyAsync(
        ReportRepository repository,
        IOptions<SettingsOptions> settingsOptions,
        int weeks = 12,
        CancellationToken cancellationToken = default)
    {
        weeks = QueryClamp.Clamp(weeks, 1, 52);
        var rows = await repository.WeeklySummaryAsync(
            weeks, settingsOptions.Value.DisplayTimezone, cancellationToken);
        return TypedResults.Json(new WeeklySummaryResponse([.. rows.Select(ToItem)]));
    }

    private static async Task<IResult> GetTopQueuesAsync(
        ReportRepository repository,
        int days = 30,
        CancellationToken cancellationToken = default)
    {
        days = QueryClamp.Clamp(days, 1, 90);
        var rows = await repository.TopQueuesAsync(days, cancellationToken: cancellationToken);
        return TypedResults.Json(new TopQueuesResponse([.. rows.Select(ToItem)]));
    }

    private static async Task<IResult> GetFiringMinutesAsync(
        ReportRepository repository,
        int days = 30,
        CancellationToken cancellationToken = default)
    {
        days = QueryClamp.Clamp(days, 1, 90);
        var rows = await repository.AlertFiringMinutesAsync(days, cancellationToken);
        return TypedResults.Json(new FiringMinutesResponse([.. rows.Select(ToItem)]));
    }

    private static PeriodSummaryResponseItem ToItem(PeriodSummaryRow row) => new(
        row.Period, row.DlqEvents, row.DlqDelta, row.Alerts);

    private static TopQueueResponseItem ToItem(TopQueueRow row) => new(
        row.Vhost, row.Queue, row.DlqEvents, row.DlqDelta, row.Incidents, row.FiringSeconds);

    private static AlertFiringMinutesResponseItem ToItem(AlertFiringMinutesRow row) => new(
        row.Rule, row.Incidents, row.FiringMinutes);
}

internal sealed record DailySummaryResponse(
    [property: JsonPropertyName("days")] IReadOnlyList<PeriodSummaryResponseItem> Days);

internal sealed record WeeklySummaryResponse(
    [property: JsonPropertyName("weeks")] IReadOnlyList<PeriodSummaryResponseItem> Weeks);

internal sealed record PeriodSummaryResponseItem(
    [property: JsonPropertyName("period")] DateTime Period,
    [property: JsonPropertyName("dlq_events")] long DlqEvents,
    [property: JsonPropertyName("dlq_delta")] decimal DlqDelta,
    [property: JsonPropertyName("alerts")] long Alerts);

internal sealed record TopQueuesResponse(
    [property: JsonPropertyName("queues")] IReadOnlyList<TopQueueResponseItem> Queues);

internal sealed record TopQueueResponseItem(
    [property: JsonPropertyName("vhost")] string? Vhost,
    [property: JsonPropertyName("queue")] string? Queue,
    [property: JsonPropertyName("dlq_events")] long DlqEvents,
    [property: JsonPropertyName("dlq_delta")] decimal DlqDelta,
    [property: JsonPropertyName("incidents")] long Incidents,
    [property: JsonPropertyName("firing_seconds")] decimal FiringSeconds);

internal sealed record FiringMinutesResponse(
    [property: JsonPropertyName("rules")] IReadOnlyList<AlertFiringMinutesResponseItem> Rules);

internal sealed record AlertFiringMinutesResponseItem(
    [property: JsonPropertyName("rule")] string Rule,
    [property: JsonPropertyName("incidents")] long Incidents,
    [property: JsonPropertyName("firing_minutes")] decimal FiringMinutes);

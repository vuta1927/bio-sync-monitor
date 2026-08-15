using System.Text.Json.Serialization;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// POST /api/config/preview-matches — ported from `preview_matches()` in
/// `app/web/routes_config.py`. Runs the SAME <see cref="QueueSelector.Select"/> the poller uses
/// against the last known queue list (`queue_state`) — no RabbitMQ round-trip, so the preview can
/// only reflect vhosts already seen by a prior poll cycle. Never touches saved config.
/// </summary>
internal static class ConfigPreviewEndpoints
{
    public static RouteGroupBuilder MapConfigPreviewEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/preview-matches", PostPreviewMatchesAsync);
        return group;
    }

    private static async Task<IResult> PostPreviewMatchesAsync(
        PreviewMatchesRequest body,
        QueueStateRepository queueStateRepository,
        CancellationToken cancellationToken)
    {
        var vhosts = body.Vhosts ?? [];
        var includePatterns = body.IncludePatterns is { Count: > 0 } ? body.IncludePatterns : ["*"];
        var previewConfig = new RuntimeConfig
        {
            Vhosts = [.. vhosts],
            AutoDiscover = body.AutoDiscover,
            IncludePatterns = [.. includePatterns],
            ExcludePatterns = [.. body.ExcludePatterns ?? []],
            DlqPatterns = [.. body.DlqPatterns ?? []],
        };

        var rows = await queueStateRepository.ListCurrentAsync(cancellationToken);
        if (vhosts.Count > 0)
        {
            var vhostSet = new HashSet<string>(vhosts, StringComparer.Ordinal);
            rows = [.. rows.Where(row => vhostSet.Contains(row.Vhost))];
        }

        var samples = rows.Select(row => new QueueSample(
            row.Vhost, row.Queue, 0, 0, 0, 0, 0.0, 0.0, 0.0, null));
        var result = QueueSelector.Select(samples, previewConfig);
        var dlqCount = result.Selected.Count(sample => sample.IsDlq);

        return TypedResults.Json(new PreviewMatchesResponse(
            result.Selected.Count,
            result.Selected.Count - dlqCount,
            dlqCount,
            result.ExcludedCount,
            [.. result.Selected.Take(50).Select(sample => sample.Name)]));
    }
}

/// <summary>Mirrors `PreviewMatchesRequest` in `app/web/config_schemas.py`: all fields optional,
/// absent list fields default to empty (empty `include_patterns` falls back to `["*"]` in the
/// handler, matching Python's `body.include_patterns or ["*"]`).</summary>
internal sealed record PreviewMatchesRequest(
    [property: JsonPropertyName("vhosts")] IReadOnlyList<string>? Vhosts = null,
    [property: JsonPropertyName("auto_discover")] bool AutoDiscover = true,
    [property: JsonPropertyName("include_patterns")] IReadOnlyList<string>? IncludePatterns = null,
    [property: JsonPropertyName("exclude_patterns")] IReadOnlyList<string>? ExcludePatterns = null,
    [property: JsonPropertyName("dlq_patterns")] IReadOnlyList<string>? DlqPatterns = null);

internal sealed record PreviewMatchesResponse(
    [property: JsonPropertyName("matched")] int Matched,
    [property: JsonPropertyName("normal")] int Normal,
    [property: JsonPropertyName("dlq")] int Dlq,
    [property: JsonPropertyName("excluded")] int Excluded,
    [property: JsonPropertyName("sample")] IReadOnlyList<string> Sample);

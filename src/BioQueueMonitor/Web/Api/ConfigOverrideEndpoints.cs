using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Rules;
using BioQueueMonitor.Web.Auth;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// GET/POST /api/config/overrides, PUT/DELETE /api/config/overrides/{id} — ported from the
/// `*_override` handlers in `app/web/routes_config.py`. Validation (`_validate_override`) rejects
/// an empty/blank `queue_pattern`, an unrecognized `rule`, or a `params` key outside the fixed
/// rule-parameter set — before any repository write.
/// </summary>
internal static partial class ConfigOverrideEndpoints
{
    private static readonly HashSet<string> KnownRules = new(StringComparer.Ordinal)
    {
        NoConsumerRule.Name, HighBacklogRule.Name, DlqGrowthRule.Name, ScrapeFailureTracker.RuleName,
    };

    private static readonly HashSet<string> AllowedParamKeys = new(StringComparer.Ordinal)
    {
        "for_minutes", "min_ready", "threshold", "min_delta",
    };

    public static RouteGroupBuilder MapConfigOverrideEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/overrides", GetOverridesAsync);
        group.MapPost("/overrides", PostOverrideAsync);
        group.MapPut("/overrides/{overrideId:long}", PutOverrideAsync);
        group.MapDelete("/overrides/{overrideId:long}", DeleteOverrideAsync);
        return group;
    }

    private static async Task<IResult> GetOverridesAsync(
        OverrideRepository repository, CancellationToken cancellationToken)
    {
        var rows = await repository.ListAllAsync(cancellationToken);
        return TypedResults.Json(new OverridesResponse([.. rows.Select(ToItem)]));
    }

    private static async Task<IResult> PostOverrideAsync(
        OverrideRequest body,
        OverrideRepository repository,
        HttpContext httpContext,
        ILogger<ConfigOverrideEndpointsLogCategory> logger,
        CancellationToken cancellationToken) =>
        await UpsertAsync(null, body, repository, httpContext, logger, cancellationToken);

    private static async Task<IResult> PutOverrideAsync(
        long overrideId,
        OverrideRequest body,
        OverrideRepository repository,
        HttpContext httpContext,
        ILogger<ConfigOverrideEndpointsLogCategory> logger,
        CancellationToken cancellationToken) =>
        await UpsertAsync(overrideId, body, repository, httpContext, logger, cancellationToken);

    private static async Task<IResult> DeleteOverrideAsync(
        long overrideId,
        OverrideRepository repository,
        HttpContext httpContext,
        ILogger<ConfigOverrideEndpointsLogCategory> logger,
        CancellationToken cancellationToken)
    {
        var deleted = await repository.DeleteAsync(overrideId, cancellationToken);
        if (!deleted)
        {
            return TypedResults.Json(new DetailBody("override not found"), statusCode: StatusCodes.Status404NotFound);
        }

        LogOverrideDeleted(logger, overrideId, httpContext.GetActor());
        return TypedResults.Json(new DeletedResponse(true));
    }

    private static async Task<IResult> UpsertAsync(
        long? overrideId,
        OverrideRequest body,
        OverrideRepository repository,
        HttpContext httpContext,
        ILogger<ConfigOverrideEndpointsLogCategory> logger,
        CancellationToken cancellationToken)
    {
        if (Validate(body) is { } error)
        {
            return TypedResults.Json(new DetailBody(error), statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var actor = httpContext.GetActor();
        var savedId = await repository.UpsertAsync(
            overrideId,
            body.Vhost,
            body.QueuePattern,
            body.Rule,
            body.AlertsEnabled,
            (body.Params ?? []).ToJsonString(),
            body.Note,
            actor,
            cancellationToken);
        LogOverrideSaved(logger, savedId, actor);
        return TypedResults.Json(new SavedOverrideResponse(savedId));
    }

    private static string? Validate(OverrideRequest body)
    {
        if (string.IsNullOrWhiteSpace(body.QueuePattern))
        {
            return "queue_pattern must not be empty";
        }

        if (body.Rule is { } rule && !KnownRules.Contains(rule))
        {
            return $"unknown rule: {rule}";
        }

        if (body.Params is { } paramsObject)
        {
            var unknownKeys = paramsObject.Select(pair => pair.Key).Where(key => !AllowedParamKeys.Contains(key)).ToArray();
            if (unknownKeys.Length > 0)
            {
                Array.Sort(unknownKeys, StringComparer.Ordinal);
                return $"unknown param keys: [{string.Join(", ", unknownKeys.Select(key => $"'{key}'"))}]";
            }
        }

        return null;
    }

    private static OverrideResponseItem ToItem(OverrideRow row) => new(
        row.Id,
        row.Vhost,
        row.QueuePattern,
        row.Rule,
        row.AlertsEnabled,
        JsonNode.Parse(row.ParamsJson)?.AsObject() ?? [],
        row.Note,
        row.UpdatedAt,
        row.UpdatedBy);

    [LoggerMessage(0, LogLevel.Information, "override {OverrideId} saved by {Actor}")]
    private static partial void LogOverrideSaved(ILogger logger, long overrideId, string actor);
    [LoggerMessage(1, LogLevel.Information, "override {OverrideId} deleted by {Actor}")]
    private static partial void LogOverrideDeleted(ILogger logger, long overrideId, string actor);
}

/// <summary>Non-static marker used purely to name the `ILogger&lt;T&gt;` category for override
/// create/update/delete audit logs.</summary>
internal sealed class ConfigOverrideEndpointsLogCategory;

/// <summary>`AlertsEnabled` defaults to `true` — matches Pydantic's `alerts_enabled: bool = True`
/// in `app/web/config_schemas.py`. Without an explicit default here, System.Text.Json's
/// constructor-based record deserialization silently binds a missing `alerts_enabled` key to
/// `false` (the CLR default), not the parameter's absence being "use the default" — omitting the
/// field from a create/update request would otherwise create a disabled override by accident.</summary>
internal sealed record OverrideRequest(
    [property: JsonPropertyName("vhost")] string? Vhost,
    [property: JsonPropertyName("queue_pattern")] string QueuePattern,
    [property: JsonPropertyName("rule")] string? Rule,
    [property: JsonPropertyName("alerts_enabled")] bool AlertsEnabled = true,
    [property: JsonPropertyName("params")] JsonObject? Params = null,
    [property: JsonPropertyName("note")] string? Note = null);

internal sealed record OverridesResponse(
    [property: JsonPropertyName("overrides")] IReadOnlyList<OverrideResponseItem> Overrides);

internal sealed record OverrideResponseItem(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("vhost")] string? Vhost,
    [property: JsonPropertyName("queue_pattern")] string QueuePattern,
    [property: JsonPropertyName("rule")] string? Rule,
    [property: JsonPropertyName("alerts_enabled")] bool AlertsEnabled,
    [property: JsonPropertyName("params")] JsonObject Params,
    [property: JsonPropertyName("note")] string? Note,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("updated_by")] string? UpdatedBy);

internal sealed record SavedOverrideResponse([property: JsonPropertyName("id")] long Id);

internal sealed record DeletedResponse([property: JsonPropertyName("deleted")] bool Deleted);

using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Web.Auth;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// GET/PUT /api/config — ported from `get_config()`/`put_config()` in `app/web/routes_config.py`.
/// PUT is a merge-patch onto the current runtime config with optimistic concurrency (`version`)
/// and server-side validation; <see cref="ConfigService.SaveAsync"/> already drops secret and
/// unknown keys before persisting (see its own doc comment), so this handler is a thin HTTP
/// wrapper mapping its exceptions to 409/422.
/// </summary>
internal static partial class ConfigEndpoints
{
    public static RouteGroupBuilder MapConfigEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("", GetConfigAsync);
        group.MapPut("", PutConfigAsync);
        return group;
    }

    private static async Task<IResult> GetConfigAsync(
        ConfigService configService,
        IConfigRepository configRepository,
        IOptions<SettingsOptions> settingsOptions,
        CancellationToken cancellationToken)
    {
        var row = await configRepository.LoadAsync(cancellationToken);
        return TypedResults.Json(BuildResponse(configService.Get(), row, settingsOptions.Value), ConfigJson.Options);
    }

    private static async Task<IResult> PutConfigAsync(
        ConfigUpdateRequest body,
        ConfigService configService,
        IConfigRepository configRepository,
        IOptions<SettingsOptions> settingsOptions,
        HttpContext httpContext,
        ILogger<ConfigEndpointsLogCategory> logger,
        CancellationToken cancellationToken)
    {
        var actor = httpContext.GetActor();
        EffectiveConfig effective;
        try
        {
            effective = await configService.SaveAsync(body.Data ?? [], actor, body.Version, cancellationToken);
        }
        catch (ConfigConflictException exception)
        {
            return TypedResults.Json(new DetailBody(exception.Message), statusCode: StatusCodes.Status409Conflict);
        }
        catch (ConfigValidationException exception)
        {
            return TypedResults.Json(
                new ValidationErrorBody([.. exception.Errors.Select(pair => new FieldError(pair.Key, pair.Value))]),
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        LogConfigSaved(logger, effective.Version, actor);
        var row = await configRepository.LoadAsync(cancellationToken);
        return TypedResults.Json(BuildResponse(effective, row, settingsOptions.Value), ConfigJson.Options);
    }

    private static ConfigResponse BuildResponse(EffectiveConfig effective, ConfigRow? row, SettingsOptions settings) =>
        new(
            effective.Runtime,
            effective.Version,
            effective.Source,
            row is null ? null : DatabaseTimestamp.ToOffset(row.UpdatedAt),
            row?.UpdatedBy ?? "seed",
            SecretsStatusBuilder.Build(settings));

    [LoggerMessage(0, LogLevel.Information, "Config saved as version {Version} by {Actor}")]
    private static partial void LogConfigSaved(ILogger logger, int version, string actor);
}

/// <summary>Non-static marker used purely to name the `ILogger&lt;T&gt;` category for config-save audit logs.</summary>
internal sealed class ConfigEndpointsLogCategory;

/// <summary>`data` is a raw merge-patch object validated server-side by `ConfigService.SaveAsync` —
/// unknown/secret keys are silently dropped there, matching `app/web/config_schemas.py`'s
/// `ConfigUpdateRequest` (a plain `dict`, not a typed `RuntimeConfig` partial).</summary>
internal sealed record ConfigUpdateRequest(
    [property: JsonPropertyName("data")] JsonObject? Data,
    [property: JsonPropertyName("version")] int Version);

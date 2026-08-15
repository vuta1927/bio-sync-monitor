using System.Text.Json.Serialization;
using BioQueueMonitor.Configuration;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// Response/error shapes shared across the `/api/config` endpoint files (Config*Endpoints.cs).
/// Kept in one place so every handler returns the exact same envelope for a given outcome.
/// </summary>
internal sealed record ConfigResponse(
    [property: JsonPropertyName("data")] RuntimeConfig Data,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("updated_at")] DateTimeOffset? UpdatedAt,
    [property: JsonPropertyName("updated_by")] string UpdatedBy,
    [property: JsonPropertyName("secrets_status")] IReadOnlyDictionary<string, SecretStatusItem> SecretsStatus);

internal sealed record SecretStatusItem(
    [property: JsonPropertyName("configured")] bool Configured,
    [property: JsonPropertyName("hint")] string Hint);

/// <summary>
/// Ported from `build_secrets_status()` in `app/web/config_schemas.py`. `dashboard_password` is
/// deliberately excluded — it is the operator's own login credential, not a channel/connection
/// secret the Config screen's cards report status for, and even a partial hint would leak
/// characters of it to any already-authenticated user.
/// </summary>
internal static class SecretsStatusBuilder
{
    public static IReadOnlyDictionary<string, SecretStatusItem> Build(SettingsOptions settings) =>
        new Dictionary<string, SecretStatusItem>(StringComparer.Ordinal)
        {
            ["rabbitmq_password"] = Describe(settings.RabbitMqPassword),
            ["telegram_bot_token"] = Describe(settings.TelegramBotToken),
            ["smtp_password"] = Describe(settings.SmtpPassword),
        };

    private static SecretStatusItem Describe(string value) => new(value.Length > 0, Hint(value));

    private static string Hint(string value)
    {
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return value.Length > 4 ? $"{value[..4]}{new string('•', 8)}" : new string('•', value.Length);
    }
}

/// <summary>Generic `{"detail": "..."}` error body — mirrors `UnauthorizedBody`/`PollNowConflictBody`.</summary>
internal sealed record DetailBody([property: JsonPropertyName("detail")] string Detail);

internal sealed record FieldError(
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("message")] string Message);

/// <summary>`{"detail": [{"field": ..., "message": ...}, ...]}` — matches FastAPI's 422 shape
/// from `HTTPException(status_code=422, detail=errors)` in `app/web/routes_config.py`.</summary>
internal sealed record ValidationErrorBody(
    [property: JsonPropertyName("detail")] IReadOnlyList<FieldError> Detail);

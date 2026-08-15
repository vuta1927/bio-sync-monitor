using System.Collections.Immutable;
using System.Text.Json;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Converts the typed label/annotation dictionaries produced by the rule
/// engine to and from the JSON text stored in the alerts table (mirrors the
/// jsonb columns read/written via `::text` casts in <c>AlertRepository</c>).
/// </summary>
internal static class AlertAnnotationCodec
{
    public static string SerializeLabels(ImmutableDictionary<string, string> labels) =>
        JsonSerializer.Serialize(labels);

    public static string SerializeAnnotations(ImmutableDictionary<string, object?> annotations) =>
        JsonSerializer.Serialize(annotations);

    public static ImmutableDictionary<string, JsonElement> ParseAnnotations(string? annotationsJson)
    {
        if (string.IsNullOrEmpty(annotationsJson))
        {
            return ImmutableDictionary<string, JsonElement>.Empty;
        }

        using var document = JsonDocument.Parse(annotationsJson);
        var builder = ImmutableDictionary.CreateBuilder<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            builder[property.Name] = property.Value.Clone();
        }

        return builder.ToImmutable();
    }
}

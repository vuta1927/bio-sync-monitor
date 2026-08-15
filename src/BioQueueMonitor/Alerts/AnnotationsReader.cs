using System.Collections.Immutable;
using System.Text.Json;

namespace BioQueueMonitor.Alerts;

/// <summary>Typed accessors over a parsed annotations JSON object, with the
/// same "missing value" fallbacks the Python formatter used
/// (<c>dict.get(key, default)</c>).</summary>
internal static class AnnotationsReader
{
    public static string NumberOrPlaceholder(
        ImmutableDictionary<string, JsonElement> annotations, string key) =>
        annotations.TryGetValue(key, out var element) && element.ValueKind == JsonValueKind.Number
            ? element.GetRawText()
            : "?";

    public static long NumberOrDefault(
        ImmutableDictionary<string, JsonElement> annotations, string key, long fallback) =>
        annotations.TryGetValue(key, out var element) &&
        element.ValueKind == JsonValueKind.Number &&
        element.TryGetInt64(out var value)
            ? value
            : fallback;

    public static string StringOrDefault(
        ImmutableDictionary<string, JsonElement> annotations, string key, string fallback) =>
        annotations.TryGetValue(key, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? fallback
            : fallback;
}

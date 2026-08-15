using System.Collections.Immutable;
using System.Text.Json;

namespace BioQueueMonitor.Rules;

internal sealed record Condition(
    string DedupKey,
    string Rule,
    string Severity,
    string Vhost,
    string Queue,
    ImmutableDictionary<string, string> Labels,
    ImmutableDictionary<string, object?> Annotations,
    DateTimeOffset ObservedAt);

internal sealed record RuleParameters(
    bool Enabled,
    ImmutableDictionary<string, JsonElement> Thresholds,
    bool OverrideApplied = false)
{
    public int GetInt(string name, int fallback)
    {
        return GetNullableInt(name) ?? fallback;
    }

    public int? GetNullableInt(string name) =>
        Thresholds.TryGetValue(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    public static RuleParameters FromInts(params (string Name, int Value)[] values)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            builder[name] = JsonSerializer.SerializeToElement(value);
        }

        return new RuleParameters(true, builder.ToImmutable());
    }
}

internal sealed record EvaluationResult(
    ImmutableArray<Condition> Conditions,
    ImmutableArray<Data.Repositories.DlqEventRow> DlqEvents,
    bool Frozen,
    ImmutableHashSet<string> InScopeKeys)
{
    public static EvaluationResult FrozenWith(IEnumerable<Condition> conditions) => new(
        [.. conditions], [], true, []);
}

internal static class RuleKeys
{
    public static string Create(string rule, string vhost, string queue) =>
        $"{rule}:{vhost}:{queue}";
}

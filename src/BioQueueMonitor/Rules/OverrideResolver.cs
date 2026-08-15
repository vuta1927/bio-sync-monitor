using System.Collections.Immutable;
using System.Text.Json;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Rules;

internal sealed class OverrideResolver
{
    private static readonly char[] GlobCharacters = ['*', '?', '['];
    private readonly ImmutableArray<Entry> entries;

    private OverrideResolver(ImmutableArray<Entry> entries)
    {
        this.entries = entries;
    }

    public static OverrideResolver Build(IEnumerable<OverrideRow> overrides)
    {
        var entries = overrides
            .Select(row => new Entry(
                row.Id,
                row.Vhost,
                row.QueuePattern,
                row.Rule,
                row.AlertsEnabled,
                ParseParameters(row.ParamsJson)))
            .OrderBy(entry => entry.IsGlob)
            .ThenByDescending(entry => entry.QueuePattern.Length)
            .ThenBy(entry => entry.Rule is null)
            .ThenBy(entry => entry.Id)
            .ToImmutableArray();
        return new OverrideResolver(entries);
    }

    public RuleParameters? Resolve(
        string vhost,
        string queue,
        string rule,
        RuleParameters global)
    {
        foreach (var entry in entries)
        {
            if (entry.Vhost is not null && entry.Vhost != vhost ||
                entry.Rule is not null && entry.Rule != rule ||
                !GlobMatcher.IsMatch(queue, entry.QueuePattern))
            {
                continue;
            }

            if (!entry.AlertsEnabled)
            {
                return null;
            }

            return global with
            {
                Thresholds = global.Thresholds.SetItems(entry.Parameters),
                OverrideApplied = true
            };
        }

        return global;
    }

    private static ImmutableDictionary<string, JsonElement> ParseParameters(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            return document.RootElement.EnumerateObject().ToImmutableDictionary(
                property => property.Name,
                property => property.Value.Clone(),
                StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record Entry(
        long Id,
        string? Vhost,
        string QueuePattern,
        string? Rule,
        bool AlertsEnabled,
        ImmutableDictionary<string, JsonElement> Parameters)
    {
        public bool IsGlob => QueuePattern.IndexOfAny(GlobCharacters) >= 0;
    }
}

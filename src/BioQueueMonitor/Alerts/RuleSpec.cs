using System.Collections.Immutable;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Per-rule alert lifecycle configuration.
///
/// Two kinds: "state" rules need sustained duration before firing and get a
/// resolved notice; "event" rules (dlq_growth) fire immediately on the cycle
/// they're observed and resolve silently after a quiet period — a "for"
/// duration would make an event rule never fire, and a resolved notice would
/// double the DLQ message volume for no operator benefit.
/// </summary>
internal enum RuleKind
{
    State,
    Event,
}

internal sealed record RuleSpec(
    RuleKind Kind,
    int ForSeconds,
    bool SendResolved,
    int ResolveAfterSeconds,
    string Severity);

/// <summary>
/// Built fresh from <see cref="RuntimeConfig"/> on every call (never cached)
/// so a Config-screen save applies on the next cycle without a restart.
/// </summary>
internal static class RuleSpecs
{
    public static ImmutableDictionary<string, RuleSpec> For(RuntimeConfig config) =>
        ImmutableDictionary.CreateRange(StringComparer.Ordinal,
        [
            KeyValuePair.Create(
                NoConsumerRule.Name,
                new RuleSpec(
                    RuleKind.State,
                    config.RuleNoConsumerForMinutes * 60,
                    SendResolved: true,
                    ResolveAfterSeconds: 0,
                    Severity: "warning")),
            KeyValuePair.Create(
                HighBacklogRule.Name,
                new RuleSpec(
                    RuleKind.State,
                    config.RuleHighBacklogForMinutes * 60,
                    SendResolved: true,
                    ResolveAfterSeconds: 0,
                    Severity: "warning")),
            KeyValuePair.Create(
                DlqGrowthRule.Name,
                new RuleSpec(
                    RuleKind.Event,
                    ForSeconds: 0,
                    SendResolved: false,
                    config.DlqResolveAfterMinutes * 60,
                    Severity: "critical")),
            KeyValuePair.Create(
                ScrapeFailureTracker.RuleName,
                new RuleSpec(
                    RuleKind.State,
                    // the consecutive-failure threshold is already gated upstream
                    ForSeconds: 0,
                    SendResolved: true,
                    ResolveAfterSeconds: 0,
                    Severity: "critical")),
        ]);
}

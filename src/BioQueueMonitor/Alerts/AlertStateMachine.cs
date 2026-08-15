using System.Collections.Immutable;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Result of one reconcile pass: notifications to deliver plus the row
/// mutations the caller must persist (insert/update/delete). Newly inserted
/// rows carry <c>Id = null</c> until the caller assigns the database id.
/// </summary>
internal sealed record AlertReconciliation(
    ImmutableArray<Notification> Notifications,
    ImmutableArray<AlertRow> Inserted,
    ImmutableArray<AlertRow> Updated,
    ImmutableArray<long> DeletedIds);

/// <summary>
/// Alert lifecycle state machine: pending -&gt; firing -&gt; resolved.
///
/// Pure function: given the currently active (non-resolved) alerts, this
/// cycle's conditions, and the effective config, it returns notifications
/// plus the row mutations to persist. No I/O.
///
/// Frozen evaluations (poll failed) skip the resolution pass entirely: stale
/// or absent samples must never be read as "recovered" (contract from
/// phase 03).
///
/// Grace period for state-rule resolution is expressed in the schema only as
/// a last_seen timestamp (no missed-cycle counter column), so
/// <c>AlertResolveGraceCycles</c> is converted to elapsed time via the
/// current poll interval — adapts automatically if the interval changes, and
/// needs no extra migration.
/// </summary>
internal static class AlertStateMachine
{
    public static AlertReconciliation Reconcile(
        IReadOnlyDictionary<string, AlertRow> activeAlerts,
        IReadOnlyCollection<Condition> conditions,
        bool frozen,
        DateTimeOffset now,
        RuntimeConfig config,
        IReadOnlySet<string> inScopeKeys)
    {
        var specs = RuleSpecs.For(config);
        var byKey = new Dictionary<string, Condition>(StringComparer.Ordinal);
        foreach (var condition in conditions)
        {
            byKey[condition.DedupKey] = condition;
        }

        var notifications = ImmutableArray.CreateBuilder<Notification>();
        var inserted = ImmutableArray.CreateBuilder<AlertRow>();
        var updated = ImmutableArray.CreateBuilder<AlertRow>();
        var deletedIds = ImmutableArray.CreateBuilder<long>();

        foreach (var (key, condition) in byKey)
        {
            if (!specs.TryGetValue(condition.Rule, out var spec))
            {
                continue; // unknown/disabled rule surfaced a condition — ignore defensively
            }

            var forSeconds = EffectiveForSeconds(condition, spec);

            if (!activeAlerts.TryGetValue(key, out var existing))
            {
                ReconcileNewAlert(condition, spec, forSeconds, now, inserted, notifications);
                continue;
            }

            ReconcileExistingMatched(
                existing, condition, spec, forSeconds, now, config, updated, notifications);
        }

        if (frozen)
        {
            return new AlertReconciliation(
                notifications.ToImmutable(), inserted.ToImmutable(), updated.ToImmutable(), deletedIds.ToImmutable());
        }

        foreach (var (key, existing) in activeAlerts)
        {
            if (byKey.ContainsKey(key))
            {
                continue; // handled above
            }

            if (!specs.TryGetValue(existing.Rule, out var spec))
            {
                continue;
            }

            ReconcileDisappeared(
                key, existing, spec, now, config, inScopeKeys, deletedIds, updated, notifications);
        }

        return new AlertReconciliation(
            notifications.ToImmutable(), inserted.ToImmutable(), updated.ToImmutable(), deletedIds.ToImmutable());
    }

    private static void ReconcileNewAlert(
        Condition condition,
        RuleSpec spec,
        int forSeconds,
        DateTimeOffset now,
        ImmutableArray<AlertRow>.Builder inserted,
        ImmutableArray<Notification>.Builder notifications)
    {
        var row = NewAlertRow(condition, spec, now);
        if (spec.Kind == RuleKind.Event || forSeconds <= 0)
        {
            row = row with { State = "firing", StartedAt = now };
            notifications.Add(new Notification(NotificationKind.Firing, row));
        }

        inserted.Add(row);
    }

    private static void ReconcileExistingMatched(
        AlertRow existing,
        Condition condition,
        RuleSpec spec,
        int forSeconds,
        DateTimeOffset now,
        RuntimeConfig config,
        ImmutableArray<AlertRow>.Builder updated,
        ImmutableArray<Notification>.Builder notifications)
    {
        var refreshed = existing with
        {
            LastSeen = now,
            AnnotationsJson = AlertAnnotationCodec.SerializeAnnotations(condition.Annotations),
        };

        if (refreshed.State == "pending")
        {
            var elapsed = (now - refreshed.FirstSeen).TotalSeconds;
            if (elapsed >= forSeconds)
            {
                var firing = refreshed with { State = "firing", StartedAt = now };
                updated.Add(firing);
                notifications.Add(new Notification(NotificationKind.Firing, firing));
            }
            else
            {
                updated.Add(refreshed);
            }

            return;
        }

        // refreshed.State == "firing": accumulate (event alerts) and maybe repeat
        var accumulated = spec.Kind == RuleKind.Event
            ? refreshed with { EventTotal = refreshed.EventTotal + GetLong(condition.Annotations, "delta") }
            : refreshed;

        var dueRepeat = accumulated.LastNotifiedAt is { } lastNotifiedAt &&
            (now - lastNotifiedAt).TotalSeconds >= config.AlertRepeatIntervalMinutes * 60;

        updated.Add(accumulated);
        if (dueRepeat)
        {
            notifications.Add(new Notification(NotificationKind.Repeat, accumulated));
        }
    }

    private static void ReconcileDisappeared(
        string key,
        AlertRow existing,
        RuleSpec spec,
        DateTimeOffset now,
        RuntimeConfig config,
        IReadOnlySet<string> inScopeKeys,
        ImmutableArray<long>.Builder deletedIds,
        ImmutableArray<AlertRow>.Builder updated,
        ImmutableArray<Notification>.Builder notifications)
    {
        if (existing.State == "pending")
        {
            // never notified => never mention, regardless of why it disappeared
            if (existing.Id is { } pendingId)
            {
                deletedIds.Add(pendingId);
            }

            return;
        }

        // existing.State == "firing" from here
        if (!inScopeKeys.Contains(key))
        {
            // out of scope (patterns changed / override disabled / queue gone):
            // resolve SILENTLY — a config edit must never page anyone.
            updated.Add(existing with { State = "resolved", ResolvedAt = now });
            return;
        }

        if (spec.Kind == RuleKind.Event)
        {
            var quietFor = (now - existing.LastSeen).TotalSeconds;
            if (quietFor < spec.ResolveAfterSeconds)
            {
                return; // still within the quiet window, stays firing
            }
        }
        else
        {
            var graceSeconds = config.AlertResolveGraceCycles * config.PollIntervalSeconds;
            if ((now - existing.LastSeen).TotalSeconds < graceSeconds)
            {
                return; // not enough consecutive missed cycles yet
            }
        }

        var resolved = existing with { State = "resolved", ResolvedAt = now };
        updated.Add(resolved);
        if (config.AlertSendResolved && spec.SendResolved)
        {
            notifications.Add(new Notification(NotificationKind.Resolved, resolved));
        }
    }

    private static int EffectiveForSeconds(Condition condition, RuleSpec spec)
    {
        // per-queue override (phase 03) arrives as an annotation and beats the global spec
        if (condition.Annotations.TryGetValue("for_minutes", out var value) && value is not null)
        {
            return ToInt(value) * 60;
        }

        return spec.ForSeconds;
    }

    private static AlertRow NewAlertRow(Condition condition, RuleSpec spec, DateTimeOffset now)
    {
        var initialTotal = spec.Kind == RuleKind.Event ? GetLong(condition.Annotations, "delta") : 0;
        return new AlertRow(
            null,
            condition.DedupKey,
            condition.Rule,
            condition.Vhost,
            condition.Queue,
            "pending",
            condition.Severity,
            now,
            null,
            now,
            null,
            null,
            0,
            initialTotal,
            AlertAnnotationCodec.SerializeLabels(condition.Labels),
            AlertAnnotationCodec.SerializeAnnotations(condition.Annotations));
    }

    private static long GetLong(ImmutableDictionary<string, object?> annotations, string key) =>
        annotations.TryGetValue(key, out var value) && value is not null ? ToLong(value) : 0;

    private static long ToLong(object value) => value switch
    {
        long longValue => longValue,
        int intValue => intValue,
        _ => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static int ToInt(object value) => value switch
    {
        int intValue => intValue,
        long longValue => checked((int)longValue),
        _ => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture),
    };
}

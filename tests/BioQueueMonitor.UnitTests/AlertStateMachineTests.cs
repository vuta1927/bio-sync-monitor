using System.Collections.Immutable;
using BioQueueMonitor.Alerts;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Rules;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>
/// Alert state machine: pending-&gt;firing-&gt;resolved, event vs state lifecycles,
/// freeze contract, silent out-of-scope resolution, per-queue for_minutes.
/// Ported 1:1 from tests/test_alert_state_machine.py.
/// </summary>
public sealed class AlertStateMachineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PendingThenFiringAtExactlyForDuration()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { RuleNoConsumerForMinutes = 10 };
        var condition = MakeCondition(annotations: new Dictionary<string, object?>
        {
            ["messages_ready"] = 5,
            ["consumers"] = 0,
        });
        var scope = Scope(condition);

        Assert.Empty(harness.Reconcile([condition], false, T0, config, scope));
        var row = harness.SingleRow();
        Assert.Equal("pending", row.State);

        // not yet elapsed
        Assert.Empty(harness.Reconcile([condition], false, T0.AddMinutes(5), config, scope));
        Assert.Equal("pending", harness[row.Id!.Value].State);

        // elapsed >= for_minutes => firing + one notification
        var notes = harness.Reconcile([condition], false, T0.AddMinutes(10), config, scope);
        var note = Assert.Single(notes);
        Assert.Equal(NotificationKind.Firing, note.Kind);
        Assert.Equal("firing", harness[row.Id!.Value].State);
    }

    [Fact]
    public void PendingDisappearingProducesNoNotification()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { RuleNoConsumerForMinutes = 10 };
        var condition = MakeCondition();
        var scope = Scope(condition);

        harness.Reconcile([condition], false, T0, config, scope);
        Assert.Single(harness.RowsById);

        // condition vanishes before reaching `for` => delete, never mention
        var notes = harness.Reconcile([], false, T0.AddMinutes(2), config, scope);
        Assert.Empty(notes);
        Assert.Empty(harness.RowsById);
    }

    [Fact]
    public void FiringRepeatsOnlyAfterRepeatInterval()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { AlertRepeatIntervalMinutes = 240 };
        // immediate firing; not the point here
        var condition = MakeCondition(annotations: new Dictionary<string, object?> { ["for_minutes"] = 0 });
        var scope = Scope(condition);

        var notes = harness.Reconcile([condition], false, T0, config, scope);
        Assert.Equal(NotificationKind.Firing, notes[0].Kind);
        var rowId = notes[0].Alert.Id!.Value;
        harness.MarkNotified(rowId, T0); // simulate dispatcher having sent it

        // well within repeat interval => no repeat
        var notes2 = harness.Reconcile([condition], false, T0.AddHours(1), config, scope);
        Assert.Empty(notes2);

        // past repeat interval => exactly one repeat
        var notes3 = harness.Reconcile([condition], false, T0.AddHours(5), config, scope);
        var repeat = Assert.Single(notes3);
        Assert.Equal(NotificationKind.Repeat, repeat.Kind);
    }

    [Fact]
    public void ResolvedAfterGracePeriod()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { AlertResolveGraceCycles = 1, PollIntervalSeconds = 30 };
        var condition = MakeCondition(annotations: new Dictionary<string, object?> { ["for_minutes"] = 0 });
        var scope = Scope(condition);

        harness.Reconcile([condition], false, T0, config, scope);
        var row = harness.SingleRow();
        Assert.Equal("firing", row.State);

        // missing, grace = 1 cycle * 30s = 30s => resolved with notification
        var notes = harness.Reconcile([], false, T0.AddSeconds(31), config, scope);
        var note = Assert.Single(notes);
        Assert.Equal(NotificationKind.Resolved, note.Kind);
        Assert.Equal("resolved", harness[row.Id!.Value].State);
        Assert.NotNull(harness[row.Id!.Value].ResolvedAt);
    }

    [Fact]
    public void FrozenSkipsResolutionEntirely()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig();
        var condition = MakeCondition(annotations: new Dictionary<string, object?> { ["for_minutes"] = 0 });
        var scope = Scope(condition);

        harness.Reconcile([condition], false, T0, config, scope);
        var row = harness.SingleRow();
        Assert.Equal("firing", row.State);

        // condition absent AND frozen => must NOT resolve (stale data, not recovery)
        var notes = harness.Reconcile([], true, T0.AddHours(10), config, scope);
        Assert.Empty(notes);
        Assert.Equal("firing", harness[row.Id!.Value].State);
    }

    [Fact]
    public void EventAlertFiresImmediatelyAccumulatesThenResolvesSilently()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { DlqResolveAfterMinutes = 30 };
        var cond1 = MakeCondition(
            rule: "dlq_growth",
            queue: "dlq",
            annotations: new Dictionary<string, object?> { ["delta"] = 3L, ["total_messages"] = 3L });
        var scope = Scope(cond1);

        var notes1 = harness.Reconcile([cond1], false, T0, config, scope);
        var note1 = Assert.Single(notes1);
        Assert.Equal(NotificationKind.Firing, note1.Kind);
        var row = harness.SingleRow();
        Assert.Equal(3, row.EventTotal);

        // second burst: accumulates, no new message until repeat interval (default 240m)
        var cond2 = MakeCondition(
            rule: "dlq_growth",
            queue: "dlq",
            annotations: new Dictionary<string, object?> { ["delta"] = 5L, ["total_messages"] = 8L });
        var notes2 = harness.Reconcile([cond2], false, T0.AddMinutes(5), config, scope);
        Assert.Empty(notes2);
        Assert.Equal(8, harness[row.Id!.Value].EventTotal);

        // quiet for dlq_resolve_after_minutes => resolved SILENTLY (never notifies resolved)
        var notes3 = harness.Reconcile([], false, T0.AddMinutes(5 + 31), config, scope);
        Assert.Empty(notes3);
        Assert.Equal("resolved", harness[row.Id!.Value].State);
    }

    [Fact]
    public void RestartReloadDoesNotDuplicateFiringNotification()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig();
        var condition = MakeCondition(annotations: new Dictionary<string, object?> { ["for_minutes"] = 0 });
        var scope = Scope(condition);

        var notes1 = harness.Reconcile([condition], false, T0, config, scope);
        Assert.Single(notes1); // fired once

        // "restart": condition still true next cycle, alert already firing, not yet
        // notified in this harness's last_notified_at (dispatcher hasn't run) —
        // reconcile itself must not re-emit a firing notification for the same alert
        var notes2 = harness.Reconcile([condition], false, T0.AddSeconds(30), config, scope);
        Assert.Empty(notes2); // no duplicate; repeat-interval also not elapsed
    }

    [Fact]
    public void OutOfScopeAlertResolvesSilently()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig();
        var condition = MakeCondition(
            queue: "ops.heartbeat",
            annotations: new Dictionary<string, object?> { ["for_minutes"] = 0 });
        var scope = Scope(condition);

        harness.Reconcile([condition], false, T0, config, scope);
        var row = harness.SingleRow();
        Assert.Equal("firing", row.State);

        // queue no longer in scope (override disabled it / pattern changed) => silent resolve
        var notes = harness.Reconcile([], false, T0.AddHours(1), config, ImmutableHashSet<string>.Empty);
        Assert.Empty(notes); // NO notification despite being resolved
        Assert.Equal("resolved", harness[row.Id!.Value].State);
    }

    [Fact]
    public void PerQueueForMinutesOverrideBeatsGlobal()
    {
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { RuleNoConsumerForMinutes = 10 }; // global: 10 minutes
        var condition = MakeCondition(
            queue: "etc.transaction.sync",
            annotations: new Dictionary<string, object?> { ["for_minutes"] = 2 });
        var scope = Scope(condition);

        harness.Reconcile([condition], false, T0, config, scope);
        var row = harness.SingleRow();
        Assert.Equal("pending", row.State);

        // 2 minutes elapsed: override says fire now, global (10m) would not have
        var notes = harness.Reconcile([condition], false, T0.AddMinutes(2), config, scope);
        var note = Assert.Single(notes);
        Assert.Equal(NotificationKind.Firing, note.Kind);
    }

    [Fact]
    public void ScopeCheckDoesNotApplyToPendingAlerts()
    {
        // A pending alert (never notified) that goes out of scope is DELETED, not
        // resolved-with-notification — same as any other pending disappearance.
        var harness = new ReconcileHarness();
        var config = new RuntimeConfig { RuleNoConsumerForMinutes = 10 };
        var condition = MakeCondition();

        harness.Reconcile([condition], false, T0, config, Scope(condition));
        Assert.Equal("pending", harness.SingleRow().State);

        // goes out of scope while still pending
        var notes = harness.Reconcile([], false, T0.AddMinutes(1), config, ImmutableHashSet<string>.Empty);
        Assert.Empty(notes);
        Assert.Empty(harness.RowsById);
    }

    private static ImmutableHashSet<string> Scope(Condition condition) =>
        ImmutableHashSet.Create(StringComparer.Ordinal, condition.DedupKey);

    private static Condition MakeCondition(
        string rule = "no_consumer_backlog",
        string vhost = "/",
        string queue = "demo",
        string severity = "warning",
        IReadOnlyDictionary<string, object?>? annotations = null) =>
        new(
            RuleKeys.Create(rule, vhost, queue),
            rule,
            severity,
            vhost,
            queue,
            RuleAnnotations.Labels(rule, vhost, queue),
            (annotations ?? new Dictionary<string, object?>()).ToImmutableDictionary(StringComparer.Ordinal),
            DateTimeOffset.UtcNow);

    /// <summary>In-memory stand-in for the eventual repository-backed persistence
    /// step, matching the shape of the Python FakeAlertRepo test double.</summary>
    private sealed class ReconcileHarness
    {
        private readonly Dictionary<long, AlertRow> rowsById = [];
        private long nextId = 1;

        public IReadOnlyDictionary<long, AlertRow> RowsById => rowsById;

        public AlertRow this[long id] => rowsById[id];

        public AlertRow SingleRow() => Assert.Single(rowsById.Values);

        public void MarkNotified(long id, DateTimeOffset notifiedAt) =>
            rowsById[id] = rowsById[id] with { LastNotifiedAt = notifiedAt };

        public ImmutableArray<Notification> Reconcile(
            IReadOnlyCollection<Condition> conditions,
            bool frozen,
            DateTimeOffset now,
            RuntimeConfig config,
            IReadOnlySet<string> inScopeKeys)
        {
            var active = rowsById.Values
                .Where(row => row.State != "resolved")
                .ToDictionary(row => row.DedupKey, StringComparer.Ordinal);

            var result = AlertStateMachine.Reconcile(active, conditions, frozen, now, config, inScopeKeys);

            var idByKey = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var row in result.Inserted)
            {
                var assigned = row with { Id = nextId };
                rowsById[nextId] = assigned;
                idByKey[row.DedupKey] = nextId;
                nextId++;
            }

            foreach (var row in result.Updated)
            {
                if (row.Id is { } id)
                {
                    rowsById[id] = row;
                }
            }

            foreach (var id in result.DeletedIds)
            {
                rowsById.Remove(id);
            }

            return
            [
                .. result.Notifications.Select(notification =>
                    notification.Alert.Id is null &&
                    idByKey.TryGetValue(notification.Alert.DedupKey, out var assignedId)
                        ? notification with { Alert = notification.Alert with { Id = assignedId } }
                        : notification),
            ];
        }
    }
}

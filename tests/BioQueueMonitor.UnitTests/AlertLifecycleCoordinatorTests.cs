using System.Collections.Immutable;
using BioQueueMonitor.Alerts;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Rules;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>
/// AlertLifecycleCoordinator: the persistence wiring between the pure AlertStateMachine and
/// AlertRepository/NotificationBuffer — load active alerts, reconcile, persist mutations,
/// assign real ids to newly inserted rows before their notifications reach the buffer.
/// </summary>
public sealed class AlertLifecycleCoordinatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static Condition MakeCondition(string queue = "q1", Dictionary<string, object?>? annotations = null) => new(
        RuleKeys.Create("dlq_growth", "/", queue),
        "dlq_growth",
        "warning",
        "/",
        queue,
        ImmutableDictionary<string, string>.Empty,
        (annotations ?? new Dictionary<string, object?> { ["delta"] = 3, ["total_messages"] = 3 })
            .ToImmutableDictionary(StringComparer.Ordinal),
        T0);

    [Fact]
    public async Task NewImmediatelyFiringEventAlertGetsPersistedIdBeforeReachingBuffer()
    {
        var alertRepo = new FakeAlertPersistence();
        var time = new FakeTimeProvider();
        time.SetUtcNow(T0);
        using var buffer = new NotificationBuffer(time);
        var coordinator = new AlertLifecycleCoordinator(alertRepo, buffer);
        var condition = MakeCondition();
        var config = new RuntimeConfig { RuleDlqEnabled = true };

        await coordinator.ReconcileAsync(
            [condition], frozen: false, T0, config, new HashSet<string> { condition.DedupKey },
            TestContext.Current.CancellationToken);

        Assert.Single(alertRepo.Rows); // inserted
        var persistedId = alertRepo.Rows.Keys.Single();
        var due = await buffer.SnapshotIfDueAsync(true, 0, 0, TestContext.Current.CancellationToken);
        var notification = Assert.Single(due);
        Assert.Equal(persistedId, notification.Alert.Id);
    }

    [Fact]
    public async Task DisappearedPendingAlertIsDeletedAndNeverEnqueued()
    {
        var alertRepo = new FakeAlertPersistence();
        var time = new FakeTimeProvider();
        var pendingRow = AlertsTestFactory.MakeAlertRow(1) with { State = "pending" };
        alertRepo.Rows[1] = pendingRow;
        using var buffer = new NotificationBuffer(time);
        var coordinator = new AlertLifecycleCoordinator(alertRepo, buffer);
        var config = new RuntimeConfig();

        await coordinator.ReconcileAsync(
            [], frozen: false, T0, config, new HashSet<string>(), TestContext.Current.CancellationToken);

        Assert.Empty(alertRepo.Rows);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public async Task FrozenPollLeavesExistingAlertsUntouched()
    {
        var alertRepo = new FakeAlertPersistence();
        var time = new FakeTimeProvider();
        var firingRow = AlertsTestFactory.MakeAlertRow(1);
        alertRepo.Rows[1] = firingRow;
        using var buffer = new NotificationBuffer(time);
        var coordinator = new AlertLifecycleCoordinator(alertRepo, buffer);
        var config = new RuntimeConfig();

        await coordinator.ReconcileAsync(
            [], frozen: true, T0, config, new HashSet<string>(), TestContext.Current.CancellationToken);

        Assert.Single(alertRepo.Rows);
        Assert.Equal("firing", alertRepo.Rows[1].State); // untouched, not resolved by a frozen poll
        Assert.Equal(0, buffer.Count);
    }
}

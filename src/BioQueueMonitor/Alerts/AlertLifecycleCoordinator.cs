using System.Collections.Immutable;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Wires the pure <see cref="AlertStateMachine"/> to durable storage and the dispatch
/// buffer: loads active alerts, reconciles, persists inserted/updated/deleted rows,
/// assigns real database ids to newly inserted rows before their notifications reach the
/// buffer, then enqueues those notifications for later batched delivery.
/// </summary>
internal sealed class AlertLifecycleCoordinator(IAlertPersistence alertRepository, NotificationBuffer buffer)
{
    /// <summary>
    /// Startup reconciliation: firing alerts never notified (e.g. after a crash mid-cycle)
    /// get queued once — never duplicated on a clean restart. Mirrors Python's
    /// <c>main.py</c> "unnotified = await alert_repo.firing_unnotified()" step, which ran
    /// once before the dispatcher's run loop started.
    /// </summary>
    public async Task ReconcileUnnotifiedOnStartupAsync(CancellationToken cancellationToken)
    {
        var unnotified = await alertRepository.FiringUnnotifiedAsync(cancellationToken);
        if (unnotified.Count == 0)
        {
            return;
        }

        var notifications = unnotified
            .Select(row => new Notification(NotificationKind.Firing, row))
            .ToImmutableArray();
        await buffer.EnqueueAsync(notifications, cancellationToken);
    }

    public async Task ReconcileAsync(
        IReadOnlyCollection<Condition> conditions,
        bool frozen,
        DateTimeOffset now,
        RuntimeConfig config,
        IReadOnlySet<string> inScopeKeys,
        CancellationToken cancellationToken)
    {
        var active = await alertRepository.LoadActiveAsync(cancellationToken);
        var reconciliation = AlertStateMachine.Reconcile(active, conditions, frozen, now, config, inScopeKeys);

        var idByDedupKey = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in reconciliation.Inserted)
        {
            idByDedupKey[row.DedupKey] = await alertRepository.InsertAsync(row, cancellationToken);
        }

        foreach (var row in reconciliation.Updated)
        {
            await alertRepository.UpdateAsync(row, cancellationToken);
        }

        foreach (var deletedId in reconciliation.DeletedIds)
        {
            await alertRepository.DeleteAsync(deletedId, cancellationToken);
        }

        if (reconciliation.Notifications.IsEmpty)
        {
            return;
        }

        var withPersistedIds = reconciliation.Notifications
            .Select(notification => notification.Alert.Id is not null
                ? notification
                : notification with { Alert = notification.Alert with { Id = idByDedupKey[notification.Alert.DedupKey] } })
            .ToImmutableArray();

        await buffer.EnqueueAsync(withPersistedIds, cancellationToken);
    }
}

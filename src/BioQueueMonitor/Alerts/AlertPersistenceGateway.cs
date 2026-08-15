using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Narrow persistence surface the alert lifecycle/dispatch layer needs from
/// <see cref="AlertRepository"/> and <see cref="NotificationRepository"/>. Both concrete
/// repositories are sealed, connection-owning classes (phase 02's Data layer, left
/// untouched here); these interfaces + gateway adapters let dispatcher/coordinator logic
/// be unit tested with in-memory fakes instead of a real PostgreSQL connection.
/// </summary>
internal interface IAlertPersistence
{
    Task<IReadOnlyDictionary<string, AlertRow>> LoadActiveAsync(CancellationToken cancellationToken);

    Task<long> InsertAsync(AlertRow row, CancellationToken cancellationToken);

    Task UpdateAsync(AlertRow row, CancellationToken cancellationToken);

    Task DeleteAsync(long alertId, CancellationToken cancellationToken);

    Task TouchNotifiedAsync(IReadOnlyCollection<long> alertIds, DateTimeOffset now, CancellationToken cancellationToken);

    Task<IReadOnlyList<AlertRow>> FiringUnnotifiedAsync(CancellationToken cancellationToken);
}

internal interface INotificationAudit
{
    Task InsertAsync(
        DateTimeOffset ts,
        string channel,
        string kind,
        IReadOnlyCollection<long> alertIds,
        string status,
        string? error,
        string preview,
        CancellationToken cancellationToken);
}

internal sealed class AlertRepositoryGateway(AlertRepository repository) : IAlertPersistence
{
    public Task<IReadOnlyDictionary<string, AlertRow>> LoadActiveAsync(CancellationToken cancellationToken) =>
        repository.LoadActiveAsync(cancellationToken);

    public Task<long> InsertAsync(AlertRow row, CancellationToken cancellationToken) =>
        repository.InsertAsync(row, cancellationToken);

    public Task UpdateAsync(AlertRow row, CancellationToken cancellationToken) =>
        repository.UpdateAsync(row, cancellationToken);

    public Task DeleteAsync(long alertId, CancellationToken cancellationToken) =>
        repository.DeleteAsync(alertId, cancellationToken);

    public Task TouchNotifiedAsync(
        IReadOnlyCollection<long> alertIds, DateTimeOffset now, CancellationToken cancellationToken) =>
        repository.TouchNotifiedAsync(alertIds, now, cancellationToken);

    public Task<IReadOnlyList<AlertRow>> FiringUnnotifiedAsync(CancellationToken cancellationToken) =>
        repository.FiringUnnotifiedAsync(cancellationToken);
}

internal sealed class NotificationRepositoryGateway(NotificationRepository repository) : INotificationAudit
{
    public Task InsertAsync(
        DateTimeOffset ts,
        string channel,
        string kind,
        IReadOnlyCollection<long> alertIds,
        string status,
        string? error,
        string preview,
        CancellationToken cancellationToken) =>
        repository.InsertAsync(ts, channel, kind, alertIds, status, error, preview, cancellationToken);
}

using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Rules;

internal interface IDlqEventWriter
{
    Task WriteAsync(
        IReadOnlyCollection<DlqEventRow> events,
        CancellationToken cancellationToken);
}

internal sealed class DlqEventWriter(DlqEventRepository repository) : IDlqEventWriter
{
    public Task WriteAsync(
        IReadOnlyCollection<DlqEventRow> events,
        CancellationToken cancellationToken) =>
        repository.InsertBatchAsync(events, cancellationToken);
}

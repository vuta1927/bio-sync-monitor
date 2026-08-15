using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Polling;

internal interface IOverrideSource
{
    Task<IReadOnlyList<OverrideRow>> ListAllAsync(CancellationToken cancellationToken);
}

internal sealed class OverrideSource(OverrideRepository repository) : IOverrideSource
{
    public Task<IReadOnlyList<OverrideRow>> ListAllAsync(CancellationToken cancellationToken) =>
        repository.ListAllAsync(cancellationToken);
}

namespace BioQueueMonitor.Data.Repositories;

internal interface IPollPersistence
{
    Task<IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow>> LoadPreviousAsync(
        CancellationToken cancellationToken);

    Task<int> PersistSuccessAsync(
        DateTimeOffset timestamp,
        IReadOnlyCollection<QueueSampleRow> samples,
        Func<int> elapsedMilliseconds,
        CancellationToken cancellationToken);

    Task RecordFailureAsync(
        DateTimeOffset timestamp,
        int durationMs,
        string error,
        CancellationToken cancellationToken);

    Task<int> LeadingFailureCountAsync(CancellationToken cancellationToken);
}

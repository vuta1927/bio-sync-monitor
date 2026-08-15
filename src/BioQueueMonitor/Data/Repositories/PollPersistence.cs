using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class PollPersistence(
    NpgsqlDataSource dataSource,
    QueueStateRepository queueStates,
    PollRunRepository pollRuns) : IPollPersistence
{
    public Task<IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow>> LoadPreviousAsync(
        CancellationToken cancellationToken) => queueStates.LoadAllAsync(cancellationToken);

    public async Task<int> PersistSuccessAsync(
        DateTimeOffset timestamp,
        IReadOnlyCollection<QueueSampleRow> samples,
        Func<int> elapsedMilliseconds,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (samples.Count > 0)
        {
            await using var batch = new NpgsqlBatch(connection, transaction);
            var utcTimestamp = DatabaseTimestamp.ToUtc(timestamp);
            foreach (var sample in samples)
            {
                batch.BatchCommands.Add(SnapshotRepository.CreateInsertCommand(utcTimestamp, sample));
                batch.BatchCommands.Add(QueueStateRepository.CreateUpsertCommand(utcTimestamp, sample));
            }

            await batch.ExecuteNonQueryAsync(cancellationToken);
        }

        var durationMs = elapsedMilliseconds();
        await connection.ExecuteAsync(new CommandDefinition(
            PollRunRepository.InsertSql,
            PollRunRepository.Parameters(timestamp, true, durationMs, samples.Count, null),
            transaction,
            cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return durationMs;
    }

    public Task RecordFailureAsync(
        DateTimeOffset timestamp,
        int durationMs,
        string error,
        CancellationToken cancellationToken) =>
        pollRuns.InsertAsync(timestamp, false, durationMs, 0, error, cancellationToken);

    public Task<int> LeadingFailureCountAsync(CancellationToken cancellationToken) =>
        pollRuns.LeadingFailureCountAsync(cancellationToken: cancellationToken);
}

using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class SnapshotRepository(NpgsqlDataSource dataSource)
{
    private const string InsertSql =
        "INSERT INTO queue_snapshots " +
        "(ts, vhost, queue, messages, messages_ready, messages_unacked, consumers, " +
        "publish_rate, deliver_rate, ack_rate, is_dlq) " +
        "VALUES (@ts, @Vhost, @Queue, @Messages, @MessagesReady, @MessagesUnacked, " +
        "@Consumers, @PublishRate, @DeliverRate, @AckRate, @IsDlq)";

    public async Task InsertBatchAsync(
        DateTimeOffset ts,
        IReadOnlyCollection<QueueSampleRow> samples,
        CancellationToken cancellationToken)
    {
        if (samples.Count == 0)
        {
            return;
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection, transaction);
        var utcTimestamp = DatabaseTimestamp.ToUtc(ts);
        foreach (var sample in samples)
        {
            batch.BatchCommands.Add(CreateInsertCommand(utcTimestamp, sample));
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<int> DeleteOlderThanAsync(int days, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM queue_snapshots " +
            "WHERE ts < now() - make_interval(days => @days)",
            new { days },
            cancellationToken: cancellationToken));
    }

    internal static NpgsqlBatchCommand CreateInsertCommand(
        DateTimeOffset timestamp,
        QueueSampleRow sample)
    {
        var command = new NpgsqlBatchCommand(InsertSql);
        command.Parameters.AddWithValue("ts", NpgsqlDbType.TimestampTz, timestamp);
        command.Parameters.AddWithValue("Vhost", NpgsqlDbType.Text, sample.Vhost);
        command.Parameters.AddWithValue("Queue", NpgsqlDbType.Text, sample.Queue);
        command.Parameters.AddWithValue("Messages", NpgsqlDbType.Bigint, sample.Messages);
        command.Parameters.AddWithValue("MessagesReady", NpgsqlDbType.Bigint, sample.MessagesReady);
        command.Parameters.AddWithValue("MessagesUnacked", NpgsqlDbType.Bigint, sample.MessagesUnacked);
        command.Parameters.AddWithValue("Consumers", NpgsqlDbType.Integer, sample.Consumers);
        command.Parameters.AddWithValue("PublishRate", NpgsqlDbType.Double, sample.PublishRate);
        command.Parameters.AddWithValue("DeliverRate", NpgsqlDbType.Double, sample.DeliverRate);
        command.Parameters.AddWithValue("AckRate", NpgsqlDbType.Double, sample.AckRate);
        command.Parameters.AddWithValue("IsDlq", NpgsqlDbType.Boolean, sample.IsDlq);
        return command;
    }
}

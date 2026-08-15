using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class QueueStateRepository(NpgsqlDataSource dataSource)
{
    private const string UpsertSql =
        "INSERT INTO queue_state " +
        "(vhost, queue, last_ts, messages, messages_ready, messages_unacked, consumers, " +
        "publish_total, is_dlq, publish_rate, deliver_rate, ack_rate) " +
        "VALUES (@Vhost, @Queue, @ts, @Messages, @MessagesReady, @MessagesUnacked, " +
        "@Consumers, @PublishTotal, @IsDlq, @PublishRate, @DeliverRate, @AckRate) " +
        "ON CONFLICT (vhost, queue) DO UPDATE SET " +
        "last_ts = EXCLUDED.last_ts, messages = EXCLUDED.messages, " +
        "messages_ready = EXCLUDED.messages_ready, messages_unacked = EXCLUDED.messages_unacked, " +
        "consumers = EXCLUDED.consumers, publish_total = EXCLUDED.publish_total, " +
        "is_dlq = EXCLUDED.is_dlq, publish_rate = EXCLUDED.publish_rate, " +
        "deliver_rate = EXCLUDED.deliver_rate, ack_rate = EXCLUDED.ack_rate";

    public async Task<IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow>> LoadAllAsync(
        CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT vhost AS Vhost, queue AS Queue, last_ts AS LastTs, messages AS Messages, " +
            "messages_ready AS MessagesReady, messages_unacked AS MessagesUnacked, " +
            "consumers AS Consumers, publish_total AS PublishTotal, is_dlq AS IsDlq " +
            "FROM queue_state";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<QueueStateDatabaseRow>(new CommandDefinition(
            sql, cancellationToken: cancellationToken));
        return rows.ToDictionary(
            row => new QueueStateKey(row.Vhost, row.Queue),
            row => new PreviousQueueStateRow(
                DatabaseTimestamp.ToOffset(row.LastTs), row.Messages, row.MessagesReady, row.MessagesUnacked,
                row.Consumers, row.PublishTotal, row.IsDlq));
    }

    public async Task<IReadOnlyList<CurrentQueueRow>> ListCurrentAsync(
        CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT vhost AS Vhost, queue AS Queue, last_ts AS LastTs, messages AS Messages, " +
            "messages_ready AS MessagesReady, messages_unacked AS MessagesUnacked, " +
            "consumers AS Consumers, publish_rate AS PublishRate, " +
            "deliver_rate AS DeliverRate, ack_rate AS AckRate, is_dlq AS IsDlq " +
            "FROM queue_state ORDER BY vhost, queue";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<QueueStateDatabaseRow>(new CommandDefinition(
            sql, cancellationToken: cancellationToken));
        return [.. rows.Select(row => new CurrentQueueRow(
            row.Vhost,
            row.Queue,
            DatabaseTimestamp.ToOffset(row.LastTs),
            row.Messages,
            row.MessagesReady,
            row.MessagesUnacked,
            row.Consumers,
            row.PublishRate,
            row.DeliverRate,
            row.AckRate,
            row.IsDlq))];
    }

    public async Task UpsertBatchAsync(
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
            batch.BatchCommands.Add(CreateUpsertCommand(utcTimestamp, sample));
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<int> DeleteAbsentSinceAsync(int days, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM queue_state WHERE last_ts < now() - make_interval(days => @days)",
            new { days },
            cancellationToken: cancellationToken));
    }

    internal static NpgsqlBatchCommand CreateUpsertCommand(
        DateTimeOffset timestamp,
        QueueSampleRow sample)
    {
        var command = new NpgsqlBatchCommand(UpsertSql);
        command.Parameters.AddWithValue("ts", NpgsqlDbType.TimestampTz, timestamp);
        command.Parameters.AddWithValue("Vhost", NpgsqlDbType.Text, sample.Vhost);
        command.Parameters.AddWithValue("Queue", NpgsqlDbType.Text, sample.Queue);
        command.Parameters.AddWithValue("Messages", NpgsqlDbType.Bigint, sample.Messages);
        command.Parameters.AddWithValue("MessagesReady", NpgsqlDbType.Bigint, sample.MessagesReady);
        command.Parameters.AddWithValue("MessagesUnacked", NpgsqlDbType.Bigint, sample.MessagesUnacked);
        command.Parameters.AddWithValue("Consumers", NpgsqlDbType.Integer, sample.Consumers);
        command.Parameters.AddWithValue(
            "PublishTotal",
            NpgsqlDbType.Bigint,
            (object?)sample.PublishTotal ?? DBNull.Value);
        command.Parameters.AddWithValue("IsDlq", NpgsqlDbType.Boolean, sample.IsDlq);
        command.Parameters.AddWithValue("PublishRate", NpgsqlDbType.Double, sample.PublishRate);
        command.Parameters.AddWithValue("DeliverRate", NpgsqlDbType.Double, sample.DeliverRate);
        command.Parameters.AddWithValue("AckRate", NpgsqlDbType.Double, sample.AckRate);
        return command;
    }
}

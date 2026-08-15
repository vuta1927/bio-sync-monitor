using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class DlqEventRepository(NpgsqlDataSource dataSource)
{
    private const string SelectColumns =
        "ts AS Ts, vhost AS Vhost, queue AS Queue, delta AS Delta, " +
        "total_messages AS TotalMessages, detect_method AS DetectMethod ";

    public async Task InsertBatchAsync(
        IReadOnlyCollection<DlqEventRow> events,
        CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        const string sql =
            "INSERT INTO dlq_events " +
            "(ts, vhost, queue, delta, total_messages, detect_method) " +
            "VALUES (@Ts, @Vhost, @Queue, @Delta, @TotalMessages, @DetectMethod)";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var item in events)
        {
            batch.BatchCommands.Add(CreateInsertCommand(sql, item));
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DlqEventRow>> ListRecentAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DlqEventDatabaseRow>(new CommandDefinition(
            "SELECT " + SelectColumns + "FROM dlq_events ORDER BY ts DESC LIMIT @limit",
            new { limit },
            cancellationToken: cancellationToken));
        return [.. rows.Select(ToRow)];
    }

    public async Task<IReadOnlyList<DlqEventRow>> ListFilteredAsync(
        string? queue,
        int days,
        int limit,
        int offset,
        CancellationToken cancellationToken)
    {
        var sql = "SELECT " + SelectColumns + "FROM dlq_events " +
            "WHERE ts > now() - make_interval(days => @days) " +
            "AND (@queue::text IS NULL OR queue = @queue) " +
            "ORDER BY ts DESC LIMIT @limit OFFSET @offset";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DlqEventDatabaseRow>(new CommandDefinition(
            sql, new { queue, days, limit, offset }, cancellationToken: cancellationToken));
        return [.. rows.Select(ToRow)];
    }

    public async Task<long> CountFilteredAsync(
        string? queue,
        int days,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) AS Count FROM dlq_events " +
            "WHERE ts > now() - make_interval(days => @days) " +
            "AND (@queue::text IS NULL OR queue = @queue)",
            new { queue, days },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<DlqDailyCountRow>> DailyCountsAsync(
        int days = 14,
        CancellationToken cancellationToken = default)
    {
        const string sql =
            "SELECT date_trunc('day', ts) AS Day, sum(delta) AS TotalDelta, " +
            "count(*) AS Events FROM dlq_events " +
            "WHERE ts > now() - make_interval(days => @days) " +
            "GROUP BY Day ORDER BY Day";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DlqDailyCountDatabaseRow>(new CommandDefinition(
            sql, new { days }, cancellationToken: cancellationToken));
        return [.. rows.Select(row => new DlqDailyCountRow(
            DatabaseTimestamp.ToOffset(row.Day), row.TotalDelta, row.Events))];
    }

    private static NpgsqlBatchCommand CreateInsertCommand(string sql, DlqEventRow item)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddWithValue(
            "Ts",
            NpgsqlDbType.TimestampTz,
            DatabaseTimestamp.ToUtc(item.Ts));
        command.Parameters.AddWithValue("Vhost", NpgsqlDbType.Text, item.Vhost);
        command.Parameters.AddWithValue("Queue", NpgsqlDbType.Text, item.Queue);
        command.Parameters.AddWithValue("Delta", NpgsqlDbType.Bigint, item.Delta);
        command.Parameters.AddWithValue("TotalMessages", NpgsqlDbType.Bigint, item.TotalMessages);
        command.Parameters.AddWithValue("DetectMethod", NpgsqlDbType.Text, item.DetectMethod);
        return command;
    }

    private static DlqEventRow ToRow(DlqEventDatabaseRow row) => new(
        DatabaseTimestamp.ToOffset(row.Ts),
        row.Vhost,
        row.Queue,
        row.Delta,
        row.TotalMessages,
        row.DetectMethod);
}

using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class AlertRepository(NpgsqlDataSource dataSource)
{
    private const string SelectColumns =
        "id AS Id, dedup_key AS DedupKey, rule AS Rule, vhost AS Vhost, queue AS Queue, " +
        "state AS State, severity AS Severity, first_seen AS FirstSeen, " +
        "started_at AS StartedAt, last_seen AS LastSeen, resolved_at AS ResolvedAt, " +
        "last_notified_at AS LastNotifiedAt, notify_count AS NotifyCount, " +
        "event_total AS EventTotal, labels::text AS LabelsJson, " +
        "annotations::text AS AnnotationsJson ";

    public async Task<IReadOnlyDictionary<string, AlertRow>> LoadActiveAsync(
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<AlertDatabaseRow>(new CommandDefinition(
            "SELECT " + SelectColumns + "FROM alerts WHERE state <> 'resolved'",
            cancellationToken: cancellationToken));
        return rows.Select(ToRow).ToDictionary(row => row.DedupKey, StringComparer.Ordinal);
    }

    public async Task<long> InsertAsync(AlertRow row, CancellationToken cancellationToken)
    {
        const string sql =
            "INSERT INTO alerts " +
            "(dedup_key, rule, vhost, queue, state, severity, first_seen, started_at, " +
            "last_seen, event_total, labels, annotations) " +
            "VALUES (@DedupKey, @Rule, @Vhost, @Queue, @State, @Severity, @FirstSeen, " +
            "@StartedAt, @LastSeen, @EventTotal, CAST(@LabelsJson AS jsonb), " +
            "CAST(@AnnotationsJson AS jsonb)) RETURNING id";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleAsync<long>(new CommandDefinition(
            sql, Parameters(row), cancellationToken: cancellationToken));
    }

    public async Task UpdateAsync(AlertRow row, CancellationToken cancellationToken)
    {
        const string sql =
            "UPDATE alerts SET state = @State, started_at = @StartedAt, last_seen = @LastSeen, " +
            "resolved_at = @ResolvedAt, last_notified_at = @LastNotifiedAt, " +
            "notify_count = @NotifyCount, event_total = @EventTotal, " +
            "annotations = CAST(@AnnotationsJson AS jsonb) WHERE id = @Id";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            sql, Parameters(row), cancellationToken: cancellationToken));
    }

    public async Task DeleteAsync(long alertId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM alerts WHERE id = @alertId",
            new { alertId },
            cancellationToken: cancellationToken));
    }

    public async Task TouchNotifiedAsync(
        IReadOnlyCollection<long> alertIds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (alertIds.Count == 0)
        {
            return;
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE alerts SET last_notified_at = @now, notify_count = notify_count + 1 " +
            "WHERE id = ANY(CAST(@alertIds AS bigint[]))",
            new { alertIds = alertIds.ToArray(), now = DatabaseTimestamp.ToUtc(now) },
            cancellationToken: cancellationToken));
    }

    public Task<IReadOnlyList<AlertRow>> FiringUnnotifiedAsync(
        CancellationToken cancellationToken) => QueryRowsAsync(
            "SELECT " + SelectColumns +
            "FROM alerts WHERE state = 'firing' AND last_notified_at IS NULL",
            null,
            cancellationToken);

    public Task<IReadOnlyList<AlertRow>> ListHistoryAsync(
        int limit = 200,
        CancellationToken cancellationToken = default) => QueryRowsAsync(
            "SELECT " + SelectColumns + "FROM alerts ORDER BY first_seen DESC LIMIT @limit",
            new { limit },
            cancellationToken);

    public Task<IReadOnlyList<AlertRow>> ListFilteredAsync(
        string? state,
        string? rule,
        int limit,
        int offset,
        CancellationToken cancellationToken) => QueryRowsAsync(
            "SELECT " + SelectColumns +
            "FROM alerts WHERE (@state::text IS NULL OR state = @state) " +
            "AND (@rule::text IS NULL OR rule = @rule) " +
            "ORDER BY first_seen DESC LIMIT @limit OFFSET @offset",
            new { state, rule, limit, offset },
            cancellationToken);

    public async Task<long> CountFilteredAsync(
        string? state,
        string? rule,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) AS Count FROM alerts " +
            "WHERE (@state::text IS NULL OR state = @state) " +
            "AND (@rule::text IS NULL OR rule = @rule)",
            new { state, rule },
            cancellationToken: cancellationToken));
    }

    private async Task<IReadOnlyList<AlertRow>> QueryRowsAsync(
        string sql,
        object? parameters,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<AlertDatabaseRow>(new CommandDefinition(
            sql, parameters, cancellationToken: cancellationToken));
        return [.. rows.Select(ToRow)];
    }

    private static AlertRow ToRow(AlertDatabaseRow row) => new(
        row.Id,
        row.DedupKey,
        row.Rule,
        row.Vhost,
        row.Queue,
        row.State,
        row.Severity,
        DatabaseTimestamp.ToOffset(row.FirstSeen),
        DatabaseTimestamp.ToOffset(row.StartedAt),
        DatabaseTimestamp.ToOffset(row.LastSeen),
        DatabaseTimestamp.ToOffset(row.ResolvedAt),
        DatabaseTimestamp.ToOffset(row.LastNotifiedAt),
        row.NotifyCount,
        row.EventTotal,
        row.LabelsJson,
        row.AnnotationsJson);

    private static object Parameters(AlertRow row) => new
    {
        row.Id,
        row.DedupKey,
        row.Rule,
        row.Vhost,
        row.Queue,
        row.State,
        row.Severity,
        FirstSeen = DatabaseTimestamp.ToUtc(row.FirstSeen),
        StartedAt = DatabaseTimestamp.ToUtc(row.StartedAt),
        LastSeen = DatabaseTimestamp.ToUtc(row.LastSeen),
        ResolvedAt = DatabaseTimestamp.ToUtc(row.ResolvedAt),
        LastNotifiedAt = DatabaseTimestamp.ToUtc(row.LastNotifiedAt),
        row.NotifyCount,
        row.EventTotal,
        row.LabelsJson,
        row.AnnotationsJson,
    };
}

using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class NotificationRepository(NpgsqlDataSource dataSource)
{
    public async Task InsertAsync(
        DateTimeOffset ts,
        string channel,
        string kind,
        IReadOnlyCollection<long> alertIds,
        string status,
        string? error,
        string preview,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO alert_notifications " +
            "(ts, channel, kind, alert_ids, status, error, preview) " +
            "VALUES (@ts, @channel, @kind, CAST(@alertIds AS bigint[]), @status, @error, @preview)",
            new
            {
                ts = DatabaseTimestamp.ToUtc(ts),
                channel,
                kind,
                alertIds = alertIds.ToArray(),
                status,
                error = TruncateOptional(error, 500),
                preview = TruncateRequired(preview, 500)
            },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<NotificationRow>> ListRecentAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        const string sql =
            "SELECT ts AS Ts, channel AS Channel, kind AS Kind, alert_ids AS AlertIds, " +
            "status AS Status, error AS Error, preview AS Preview " +
            "FROM alert_notifications ORDER BY ts DESC LIMIT @limit";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<NotificationDatabaseRow>(new CommandDefinition(
            sql, new { limit }, cancellationToken: cancellationToken));
        return [.. rows.Select(row => new NotificationRow(
            DatabaseTimestamp.ToOffset(row.Ts),
            row.Channel,
            row.Kind,
            row.AlertIds,
            row.Status,
            row.Error,
            row.Preview))];
    }

    public async Task<DateTimeOffset?> LastTestAtAsync(
        string channel,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var timestamp = await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition(
            "SELECT ts AS Ts FROM alert_notifications " +
            "WHERE channel = @channel AND kind = 'test' ORDER BY ts DESC LIMIT 1",
            new { channel },
            cancellationToken: cancellationToken));
        return DatabaseTimestamp.ToOffset(timestamp);
    }

    private static string TruncateRequired(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];

    private static string? TruncateOptional(string? value, int maximumLength) =>
        value is null || value.Length <= maximumLength ? value : value[..maximumLength];
}

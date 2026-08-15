using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class PollRunRepository(NpgsqlDataSource dataSource)
{
    internal const string InsertSql =
        "INSERT INTO poll_runs (ts, ok, duration_ms, queue_count, error) " +
        "VALUES (@ts, @ok, @durationMs, @queueCount, @error)";

    public async Task InsertAsync(
        DateTimeOffset ts,
        bool ok,
        int durationMs,
        int queueCount,
        string? error,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            InsertSql,
            Parameters(ts, ok, durationMs, queueCount, error),
            cancellationToken: cancellationToken));
    }

    public async Task<int> LeadingFailureCountAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var outcomes = await connection.QueryAsync<bool>(new CommandDefinition(
            "SELECT ok AS Ok FROM poll_runs ORDER BY ts DESC LIMIT @limit",
            new { limit },
            cancellationToken: cancellationToken));
        var count = 0;
        foreach (var ok in outcomes)
        {
            if (ok)
            {
                break;
            }

            count++;
        }

        return count;
    }

    internal static object Parameters(
        DateTimeOffset ts,
        bool ok,
        int durationMs,
        int queueCount,
        string? error) => new
        {
            ts = DatabaseTimestamp.ToUtc(ts),
            ok,
            durationMs,
            queueCount,
            error = Truncate(error, 500),
        };

    private static string? Truncate(string? value, int maximumLength) =>
        value is null || value.Length <= maximumLength ? value : value[..maximumLength];
}

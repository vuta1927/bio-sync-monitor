using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class OverrideRepository(NpgsqlDataSource dataSource)
{
    public async Task<IReadOnlyList<OverrideRow>> ListAllAsync(
        CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT id AS Id, vhost AS Vhost, queue_pattern AS QueuePattern, rule AS Rule, " +
            "alerts_enabled AS AlertsEnabled, params::text AS ParamsJson, note AS Note, " +
            "updated_at AS UpdatedAt, updated_by AS UpdatedBy " +
            "FROM queue_rule_overrides ORDER BY id";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<OverrideDatabaseRow>(new CommandDefinition(
            sql, cancellationToken: cancellationToken));
        return [.. rows.Select(row => new OverrideRow(
            row.Id,
            row.Vhost,
            row.QueuePattern,
            row.Rule,
            row.AlertsEnabled,
            row.ParamsJson,
            row.Note,
            DatabaseTimestamp.ToOffset(row.UpdatedAt),
            row.UpdatedBy))];
    }

    public async Task<long> UpsertAsync(
        long? overrideId,
        string? vhost,
        string queuePattern,
        string? rule,
        bool alertsEnabled,
        string paramsJson,
        string? note,
        string updatedBy,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var parameters = new
        {
            overrideId,
            vhost,
            queuePattern,
            rule,
            alertsEnabled,
            paramsJson,
            note,
            updatedBy
        };
        if (overrideId is null)
        {
            const string insertSql =
                "INSERT INTO queue_rule_overrides " +
                "(vhost, queue_pattern, rule, alerts_enabled, params, note, updated_by) " +
                "VALUES (@vhost, @queuePattern, @rule, @alertsEnabled, " +
                "CAST(@paramsJson AS jsonb), @note, @updatedBy) RETURNING id";
            return await connection.QuerySingleAsync<long>(new CommandDefinition(
                insertSql, parameters, cancellationToken: cancellationToken));
        }

        const string updateSql =
            "UPDATE queue_rule_overrides SET vhost = @vhost, queue_pattern = @queuePattern, " +
            "rule = @rule, alerts_enabled = @alertsEnabled, " +
            "params = CAST(@paramsJson AS jsonb), note = @note, updated_by = @updatedBy, " +
            "updated_at = now() WHERE id = @overrideId";
        await connection.ExecuteAsync(new CommandDefinition(
            updateSql, parameters, cancellationToken: cancellationToken));
        return overrideId.Value;
    }

    public async Task<bool> DeleteAsync(long overrideId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM queue_rule_overrides WHERE id = @overrideId",
            new { overrideId },
            cancellationToken: cancellationToken));
        return affected == 1;
    }
}

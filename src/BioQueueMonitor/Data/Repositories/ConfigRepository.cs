using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed record ConfigRow(string Data, int Version, DateTime UpdatedAt, string UpdatedBy);

internal interface IConfigRepository
{
    Task SeedIfAbsentAsync(string data, CancellationToken cancellationToken);
    Task<ConfigRow?> LoadAsync(CancellationToken cancellationToken);
    Task<int?> SaveAsync(string data, int expectedVersion, string updatedBy, CancellationToken cancellationToken);
}

internal sealed class ConfigRepository(NpgsqlDataSource dataSource) : IConfigRepository
{
    public async Task SeedIfAbsentAsync(string data, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app_config (id, data, updated_by) VALUES (1, CAST(@data AS jsonb), 'seed') " +
            "ON CONFLICT (id) DO NOTHING",
            new { data }, cancellationToken: cancellationToken));
    }

    public async Task<ConfigRow?> LoadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<ConfigRow>(new CommandDefinition(
            "SELECT data::text AS Data, version AS Version, updated_at AS UpdatedAt, " +
            "updated_by AS UpdatedBy FROM app_config WHERE id = 1",
            cancellationToken: cancellationToken));
    }

    public async Task<int?> SaveAsync(
        string data,
        int expectedVersion,
        string updatedBy,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var version = await connection.QuerySingleOrDefaultAsync<int>(new CommandDefinition(
            "UPDATE app_config SET data = CAST(@data AS jsonb), version = version + 1, " +
            "updated_at = now(), updated_by = @updatedBy " +
            "WHERE id = 1 AND version = @expectedVersion RETURNING version",
            new { data, expectedVersion, updatedBy }, cancellationToken: cancellationToken));
        return version == 0 ? null : version;
    }
}

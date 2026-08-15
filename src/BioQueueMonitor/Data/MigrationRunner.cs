using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data;

internal sealed partial class MigrationRunner(NpgsqlDataSource dataSource, ILogger<MigrationRunner> logger)
{
    private const string ResourcePrefix = "BioQueueMonitor.Data.Migrations.";
    private const long MigrationLockId = 0x42494F4D; // "BIOM"; separate from the polling lock.

    public async Task<IReadOnlyList<string>> RunAsync(CancellationToken cancellationToken)
    {
        var appliedNow = new List<string>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var lockAcquired = false;
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "SELECT pg_advisory_lock(@MigrationLockId)",
                new { MigrationLockId }, cancellationToken: cancellationToken));
            lockAcquired = true;
            await connection.ExecuteAsync(new CommandDefinition(
                "CREATE TABLE IF NOT EXISTS schema_migrations (" +
                "version text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())",
                cancellationToken: cancellationToken));
            foreach (var resource in MigrationResources())
            {
                var version = resource[ResourcePrefix.Length..];
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                var alreadyApplied = await connection.QuerySingleAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = @version)",
                    new { version }, transaction, cancellationToken: cancellationToken));
                if (alreadyApplied)
                {
                    await transaction.CommitAsync(cancellationToken);
                    continue;
                }

                var sql = ReadResource(resource);
                await connection.ExecuteAsync(new CommandDefinition(sql, transaction: transaction, cancellationToken: cancellationToken));
                await connection.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO schema_migrations (version) VALUES (@version)",
                    new { version }, transaction, cancellationToken: cancellationToken));
                await transaction.CommitAsync(cancellationToken);
                LogMigrationApplied(logger, version);
                appliedNow.Add(version);
            }
        }
        finally
        {
            if (lockAcquired)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "SELECT pg_advisory_unlock(@MigrationLockId)",
                    new { MigrationLockId }));
            }
        }

        return appliedNow;
    }

    private static IEnumerable<string> MigrationResources() => typeof(MigrationRunner).Assembly
        .GetManifestResourceNames()
        .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal);

    private static string ReadResource(string name)
    {
        using var stream = typeof(MigrationRunner).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Migration resource not found: {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [LoggerMessage(0, LogLevel.Information, "Applied migration {Version}")]
    private static partial void LogMigrationApplied(ILogger logger, string version);
}

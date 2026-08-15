using System.Data;
using Dapper;
using Npgsql;

namespace BioQueueMonitor.Polling;

internal sealed class PollAdvisoryLock(NpgsqlDataSource dataSource) : IAdvisoryLock
{
    internal const long LockId = 0x42494F51;
    private readonly SemaphoreSlim gate = new(1, 1);
    private NpgsqlConnection? connection;
    private bool disposed;

    public async Task<bool> TryAcquireAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (connection is null || connection.FullState is not ConnectionState.Open)
            {
                await ResetConnectionAsync();
                connection = await dataSource.OpenConnectionAsync(cancellationToken);
            }

            return await connection.QuerySingleAsync<bool>(new CommandDefinition(
                "SELECT pg_try_advisory_lock(@lockId)",
                new { lockId = LockId },
                cancellationToken: cancellationToken));
        }
        catch
        {
            await ResetConnectionAsync();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        await gate.WaitAsync(CancellationToken.None);
        try
        {
            if (connection?.FullState is ConnectionState.Open)
            {
                try
                {
                    await connection.ExecuteAsync(new CommandDefinition(
                        "SELECT pg_advisory_unlock_all()",
                        cancellationToken: CancellationToken.None));
                }
                catch (NpgsqlException)
                {
                    // A broken session has already released its advisory locks.
                }
            }

            await ResetConnectionAsync();
            disposed = true;
        }
        finally
        {
            gate.Release();
            gate.Dispose();
        }
    }

    private async ValueTask ResetConnectionAsync()
    {
        if (connection is not null)
        {
            await connection.DisposeAsync();
            connection = null;
        }
    }
}

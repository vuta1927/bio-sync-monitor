using BioQueueMonitor.Data;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

public sealed class PollPersistenceAndAdvisoryLockTests
{
    [Fact]
    public async Task AdvisoryLockSecondHolderCannotAcquireUntilFirstReleases()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync(cancellationToken);
        var connectionString = container.GetConnectionString();

        await using var dataSourceA = NpgsqlDataSource.Create(connectionString);
        await using var dataSourceB = NpgsqlDataSource.Create(connectionString);
        var lockA = new PollAdvisoryLock(dataSourceA);
        var lockB = new PollAdvisoryLock(dataSourceB);

        Assert.True(await lockA.TryAcquireAsync(cancellationToken));
        Assert.False(await lockB.TryAcquireAsync(cancellationToken));

        await lockA.DisposeAsync();

        Assert.True(await lockB.TryAcquireAsync(cancellationToken));
        await lockB.DisposeAsync();
    }

    [Fact]
    public async Task AdvisoryLockReacquireBySameHolderRemainsTrueWhileSessionOpen()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync(cancellationToken);
        await using var dataSource = NpgsqlDataSource.Create(container.GetConnectionString());
        var pollLock = new PollAdvisoryLock(dataSource);

        Assert.True(await pollLock.TryAcquireAsync(cancellationToken));
        Assert.True(await pollLock.TryAcquireAsync(cancellationToken));

        await pollLock.DisposeAsync();
    }

    [Fact]
    public async Task PersistSuccessCancelledBeforeCommitLeavesNoPartialRows()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync(cancellationToken);
        await using var dataSource = NpgsqlDataSource.Create(container.GetConnectionString());
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync(cancellationToken);

        var queueStates = new QueueStateRepository(dataSource);
        var pollRuns = new PollRunRepository(dataSource);
        var persistence = new PollPersistence(dataSource, queueStates, pollRuns);

        var timestamp = DateTimeOffset.UtcNow;
        QueueSampleRow[] samples =
        [
            new("/", "orders", 5, 5, 0, 1, 10, 1, 1, 1, false),
            new("/", "orders.dlq", 1, 1, 0, 0, 1, 0, 0, 0, true),
        ];

        using var cancelMidTransaction = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            persistence.PersistSuccessAsync(
                timestamp,
                samples,
                () =>
                {
                    // Cancels after the snapshot/state batch has executed inside the open
                    // transaction but before the poll_runs insert and commit, proving the
                    // batch write is rolled back rather than merely never attempted.
                    cancelMidTransaction.Cancel();
                    return 0;
                },
                cancelMidTransaction.Token));

        var states = await queueStates.LoadAllAsync(cancellationToken);
        Assert.DoesNotContain(new QueueStateKey("/", "orders"), states);
        Assert.DoesNotContain(new QueueStateKey("/", "orders.dlq"), states);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var snapshotCount = await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM queue_snapshots", cancellationToken: cancellationToken));
        var pollRunCount = await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM poll_runs", cancellationToken: cancellationToken));
        Assert.Equal(0, snapshotCount);
        Assert.Equal(0, pollRunCount);
    }

    [Fact]
    public async Task PersistSuccessCommitsSnapshotsStateAndPollRunTogether()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync(cancellationToken);
        await using var dataSource = NpgsqlDataSource.Create(container.GetConnectionString());
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync(cancellationToken);

        var queueStates = new QueueStateRepository(dataSource);
        var pollRuns = new PollRunRepository(dataSource);
        var persistence = new PollPersistence(dataSource, queueStates, pollRuns);

        var timestamp = DateTimeOffset.UtcNow;
        QueueSampleRow[] samples = [new("/", "orders", 5, 5, 0, 1, 10, 1, 1, 1, false)];

        var durationMs = await persistence.PersistSuccessAsync(
            timestamp, samples, () => 0, cancellationToken);

        Assert.Equal(0, durationMs);
        var states = await queueStates.LoadAllAsync(cancellationToken);
        Assert.Contains(new QueueStateKey("/", "orders"), states);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var snapshotCount = await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM queue_snapshots", cancellationToken: cancellationToken));
        var pollRunCount = await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM poll_runs WHERE ok = true", cancellationToken: cancellationToken));
        Assert.Equal(1, snapshotCount);
        Assert.Equal(1, pollRunCount);
    }
}

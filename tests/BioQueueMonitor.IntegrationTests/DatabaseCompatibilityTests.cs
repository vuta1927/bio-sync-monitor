using System.Text.Json.Nodes;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data;
using BioQueueMonitor.Data.Repositories;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

public sealed class DatabaseCompatibilityTests
{
    [Fact]
    public async Task PythonSchemaMigrationsAndConfigRoundTripRemainCompatible()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync(cancellationToken);
        await using var dataSource = NpgsqlDataSource.Create(container.GetConnectionString());
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);

        var concurrentRunner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        var concurrentRuns = await Task.WhenAll(
            runner.RunAsync(cancellationToken),
            concurrentRunner.RunAsync(cancellationToken));
        var firstRun = concurrentRuns.SelectMany(run => run).Order(StringComparer.Ordinal).ToArray();
        var secondRun = await runner.RunAsync(cancellationToken);

        Assert.Equal([
            "001-init-queue-tables.sql",
            "002-runtime-config.sql",
            "003-dlq-events.sql",
            "004-alerts.sql",
            "005-report-indexes.sql",
        ], firstRun);
        Assert.Empty(secondRun);
        await VerifySchemaInventoryAsync(dataSource, cancellationToken);

        var repository = new ConfigRepository(dataSource);
        var service = new ConfigService(
            repository,
            Options.Create(CreateSettings()),
            NullLogger<ConfigService>.Instance);
        await service.SeedIfAbsentAsync(cancellationToken);
        var seeded = await service.ReloadAsync(cancellationToken);
        var saved = await service.SaveAsync(
            new JsonObject { ["poll_interval_seconds"] = 45 },
            "integration-test",
            seeded.Version,
            cancellationToken);

        Assert.Equal(1, seeded.Version);
        Assert.Equal(2, saved.Version);
        Assert.Equal(45, saved.Runtime.PollIntervalSeconds);
        var row = await repository.LoadAsync(cancellationToken);
        Assert.NotNull(row);
        Assert.Equal("integration-test", row.UpdatedBy);
        Assert.DoesNotContain("password", row.Data, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", row.Data, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ConfigConflictException>(() => service.SaveAsync(
            new JsonObject { ["poll_interval_seconds"] = 50 },
            "stale-writer",
            1,
            cancellationToken));
        await VerifyRepositoryRoundTripsAsync(dataSource, cancellationToken);
    }

    private static async Task VerifyRepositoryRoundTripsAsync(
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7));
        var sample = new QueueSampleRow("/", "orders", 12, 10, 2, 0, 42, 1.5, 1.2, 1.1, false);
        var bulkSamples = Enumerable.Range(0, 250)
            .Select(index => new QueueSampleRow(
                "/bulk", $"queue-{index}", index, index, 0, 1, index, 1, 1, 1, false))
            .ToArray();
        var snapshotRepository = new SnapshotRepository(dataSource);
        await snapshotRepository.InsertBatchAsync(now, [sample], cancellationToken);
        await snapshotRepository.InsertBatchAsync(now, bulkSamples, cancellationToken);
        Assert.Equal(0, await snapshotRepository.DeleteOlderThanAsync(30, cancellationToken));

        var stateRepository = new QueueStateRepository(dataSource);
        await stateRepository.UpsertBatchAsync(now, [sample], cancellationToken);
        await stateRepository.UpsertBatchAsync(now, bulkSamples, cancellationToken);
        var states = await stateRepository.LoadAllAsync(cancellationToken);
        Assert.Contains(new QueueStateKey("/", "orders"), states);
        Assert.Equal(TimeSpan.Zero, states[new QueueStateKey("/", "orders")].LastTs.Offset);
        Assert.Equal(251, (await stateRepository.ListCurrentAsync(cancellationToken)).Count);

        var pollRepository = new PollRunRepository(dataSource);
        await pollRepository.InsertAsync(now, false, 100, 0, "connection refused", cancellationToken);
        await pollRepository.InsertAsync(now.AddSeconds(1), false, 100, 0, "timeout", cancellationToken);
        Assert.Equal(2, await pollRepository.LeadingFailureCountAsync(cancellationToken: cancellationToken));

        var dlqRepository = new DlqEventRepository(dataSource);
        await dlqRepository.InsertBatchAsync(
            [new DlqEventRow(now, "/", "orders.dlq", 3, 7, "publish_counter")],
            cancellationToken);
        Assert.Single(await dlqRepository.ListRecentAsync(cancellationToken: cancellationToken));

        var alertRepository = new AlertRepository(dataSource);
        var alertId = await alertRepository.InsertAsync(new AlertRow(
            null, "no_consumer_backlog:/:orders", "no_consumer_backlog", "/", "orders",
            "firing", "warning", now.AddMinutes(-5), now.AddMinutes(-5), now, null, null,
            0, 0, "{}", "{\"messages_ready\":10}"), cancellationToken);
        await alertRepository.TouchNotifiedAsync([alertId], now, cancellationToken);
        var active = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.Equal(1, active["no_consumer_backlog:/:orders"].NotifyCount);

        var notificationRepository = new NotificationRepository(dataSource);
        await notificationRepository.InsertAsync(
            now, "telegram", "test", [alertId], "sent", null, "synthetic preview", cancellationToken);
        Assert.Single(await notificationRepository.ListRecentAsync(cancellationToken: cancellationToken));
        Assert.NotNull(await notificationRepository.LastTestAtAsync("telegram", cancellationToken));

        var overrideRepository = new OverrideRepository(dataSource);
        var overrideId = await overrideRepository.UpsertAsync(
            null, "/", "orders", "no_consumer_backlog", true, "{\"for_minutes\":2}",
            "critical", "integration-test", cancellationToken);
        Assert.Single(await overrideRepository.ListAllAsync(cancellationToken));
        Assert.True(await overrideRepository.DeleteAsync(overrideId, cancellationToken));

        var reportRepository = new ReportRepository(dataSource);
        Assert.NotEmpty(await reportRepository.DailySummaryAsync(7, "Asia/Ho_Chi_Minh", cancellationToken));
        Assert.NotEmpty(await reportRepository.TopQueuesAsync(7, cancellationToken: cancellationToken));
        Assert.NotEmpty(await reportRepository.AlertFiringMinutesAsync(7, cancellationToken));
    }

    private static async Task VerifySchemaInventoryAsync(
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var tables = (await connection.QueryAsync<string>(new CommandDefinition(
            "SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename",
            cancellationToken: cancellationToken))).ToArray();
        Assert.Equal([
            "alert_notifications", "alerts", "app_config", "dlq_events", "poll_runs",
            "queue_rule_overrides", "queue_snapshots", "queue_state", "schema_migrations",
        ], tables);

        var indexes = (await connection.QueryAsync<string>(new CommandDefinition(
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'public' ORDER BY indexname",
            cancellationToken: cancellationToken))).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("alerts_active_key", indexes);
        Assert.Contains("idx_alert_notifications_channel_kind_ts", indexes);
        Assert.Contains("idx_alerts_first_seen", indexes);
        Assert.Contains("idx_dlq_events_queue_ts", indexes);
        Assert.Contains("idx_queue_snapshots_queue_ts", indexes);

        var applied = await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM schema_migrations WHERE applied_at IS NOT NULL",
            cancellationToken: cancellationToken));
        Assert.Equal(5, applied);
    }

    private static SettingsOptions CreateSettings()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://unused:unused@localhost/unused",
            ["RABBITMQ_MGMT_URL"] = "https://rabbit.example",
            ["RABBITMQ_PASSWORD"] = "synthetic-rabbit-password",
            ["DASHBOARD_PASSWORD"] = "synthetic-dashboard-password",
        }).Build();
        var settings = new SettingsOptions();
        settings.Load(configuration);
        return settings;
    }
}

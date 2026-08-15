using System.Text.Json.Nodes;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: a runtime config write via <c>ConfigService.SaveAsync</c> (what the Config screen's
/// PATCH endpoint calls) changes rule-evaluation behavior on the very next poll cycle — no
/// restart, no cached stale threshold. Mirrors Python's
/// tests/e2e/test_runtime_config_change_flow.py.
///
/// Uses its own dedicated Postgres container rather than the fixture's shared one: seeding
/// <c>app_config</c> writes a permanent row that every other test's <c>ConfigService.ReloadAsync</c>
/// would then pick up from the same database (every poll cycle reloads config
/// unconditionally), silently overriding their env-fallback defaults. Isolating this test's
/// database keeps that mutation from leaking into the rest of the collection.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2ERuntimeConfigChangeFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task LoweringNoConsumerMinReadyMidTestChangesTheVeryNextPollCycleWithoutRestart()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-cfgchange-{Guid.NewGuid():N}";
        var vhost = $"e2e-cfgchange-vh-{Guid.NewGuid():N}";
        await E2ETestFixture.CreateVhostAsync(fixture.RabbitMqManagementUri, vhost, cancellationToken);
        await E2ETestFixture.CreateQueueAsync(fixture.RabbitMqManagementUri, queue, vhost, cancellationToken);
        await E2ETestFixture.PublishMessagesAsync(fixture.RabbitMqManagementUri, queue, vhost, 5, cancellationToken);
        await E2ETestFixture.WaitForQueueConditionAsync(
            fixture.RabbitMqManagementUri,
            queue,
            vhost,
            root => root.GetProperty("messages_ready").GetInt64() >= 5 && root.GetProperty("consumers").GetInt32() == 0,
            cancellationToken);

        await using var postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await postgres.StartAsync(cancellationToken);
        await using (var seedDataSource = NpgsqlDataSource.Create(postgres.GetConnectionString()))
        {
            await new MigrationRunner(seedDataSource, NullLogger<MigrationRunner>.Instance).RunAsync(cancellationToken);
        }

        await using var factory = fixture.CreateFactory(
            fixture.RabbitMqManagementUri,
            overrides: new Dictionary<string, string?>
            {
                ["DATABASE_URL"] = postgres.GetConnectionString(),
                ["RABBITMQ_VHOSTS"] = vhost,
            });
        using var client = factory.CreateClient();
        using var warmup = await client.GetAsync("/healthz", cancellationToken);
        warmup.EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<PollCoordinator>();
        var alertRepository = scope.ServiceProvider.GetRequiredService<AlertRepository>();
        var configService = scope.ServiceProvider.GetRequiredService<ConfigService>();
        var dedupKey = $"no_consumer_backlog:{vhost}:{queue}";

        await configService.SeedIfAbsentAsync(cancellationToken);
        var seeded = await configService.ReloadAsync(cancellationToken);
        var raised = await configService.SaveAsync(
            new JsonObject { ["rule_no_consumer_min_ready"] = 100 }, "e2e-setup", seeded.Version, cancellationToken);
        Assert.Equal(100, raised.Runtime.RuleNoConsumerMinReady);

        // With the threshold raised above the queue's actual backlog (5), the cycle must not
        // create an alert at all.
        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken));
        Assert.DoesNotContain(dedupKey, (await alertRepository.LoadActiveAsync(cancellationToken)).Keys);

        await configService.SaveAsync(
            new JsonObject { ["rule_no_consumer_min_ready"] = 1 }, "e2e-update", raised.Version, cancellationToken);

        // PollCoordinator reloads config at the start of every cycle: the very next cycle must
        // pick up the lowered threshold without any restart.
        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken));
        var afterLowered = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.True(afterLowered.TryGetValue(dedupKey, out var alert));
        Assert.Equal("pending", alert!.State);
    }
}

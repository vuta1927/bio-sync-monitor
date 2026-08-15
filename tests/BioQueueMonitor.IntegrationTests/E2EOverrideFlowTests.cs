using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: a per-queue override with <c>alerts_enabled=false</c> changes end-to-end poll-to-alert
/// behavior only for the matching queue, in the very same poll cycle a non-matching queue with
/// identical backlog/consumer conditions still alerts normally. Proves
/// <c>OverrideResolver</c>/<c>OverrideRepository</c> wiring through the real
/// <c>PollCycle</c> -&gt; <c>RuleEngine</c> pipeline against real Postgres + real RabbitMQ.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2EOverrideFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task DisablingAlertsViaOverrideSuppressesOneQueueButNotAnUnmatchedOneInTheSameCycle()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        var suppressedQueue = $"e2e-override-suppressed-{suffix}";
        var normalQueue = $"e2e-override-normal-{suffix}";
        var vhost = $"e2e-override-vh-{suffix}";
        await E2ETestFixture.CreateVhostAsync(fixture.RabbitMqManagementUri, vhost, cancellationToken);
        foreach (var queue in new[] { suppressedQueue, normalQueue })
        {
            await E2ETestFixture.CreateQueueAsync(fixture.RabbitMqManagementUri, queue, vhost, cancellationToken);
            await E2ETestFixture.PublishMessagesAsync(fixture.RabbitMqManagementUri, queue, vhost, 1, cancellationToken);
        }

        await E2ETestFixture.WaitForQueueConditionAsync(
            fixture.RabbitMqManagementUri,
            suppressedQueue,
            vhost,
            root => root.GetProperty("messages_ready").GetInt64() >= 1 && root.GetProperty("consumers").GetInt32() == 0,
            cancellationToken);
        await E2ETestFixture.WaitForQueueConditionAsync(
            fixture.RabbitMqManagementUri,
            normalQueue,
            vhost,
            root => root.GetProperty("messages_ready").GetInt64() >= 1 && root.GetProperty("consumers").GetInt32() == 0,
            cancellationToken);

        var overrides = new Dictionary<string, string?> { ["RABBITMQ_VHOSTS"] = vhost };
        await using var factory = fixture.CreateFactory(fixture.RabbitMqManagementUri, overrides);
        using var client = factory.CreateClient();
        using var warmup = await client.GetAsync("/healthz", cancellationToken);
        warmup.EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<PollCoordinator>();
        var alertRepository = scope.ServiceProvider.GetRequiredService<AlertRepository>();
        var overrideRepository = scope.ServiceProvider.GetRequiredService<OverrideRepository>();

        await overrideRepository.UpsertAsync(
            overrideId: null,
            vhost: vhost,
            queuePattern: suppressedQueue,
            rule: "no_consumer_backlog",
            alertsEnabled: false,
            paramsJson: "{}",
            note: "e2e: suppress this queue only",
            updatedBy: "e2e-test",
            cancellationToken);

        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken));

        var active = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.False(active.ContainsKey($"no_consumer_backlog:{vhost}:{suppressedQueue}"));
        Assert.True(active.ContainsKey($"no_consumer_backlog:{vhost}:{normalQueue}"));
    }
}

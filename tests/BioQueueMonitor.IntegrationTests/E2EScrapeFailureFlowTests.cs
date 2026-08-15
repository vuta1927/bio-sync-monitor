using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: RabbitMQ management API becomes unreachable (a real, stopped Testcontainers broker —
/// not a synthetic bad URL) for <c>rule_scrape_fail_after</c> consecutive poll cycles. Proves
/// two things end to end through the real wired pipeline: the resulting connection failures
/// fire a <c>monitor_scrape_failed</c> alert, AND an already-firing, unrelated alert is never
/// silently resolved during the frozen-evaluation window (phase-03 contract: a poll failure
/// must never be read as "the queue recovered"). This test owns a dedicated RabbitMQ
/// container (started/stopped locally) instead of the fixture's shared broker, since it needs
/// to actually take the broker down mid-test.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2EScrapeFailureFlowTests(E2ETestFixture fixture)
{
    private const string RabbitMqUser = "monitor";
    private const string RabbitMqPassword = "synthetic-rabbit-password";

    [Fact]
    public async Task ConsecutiveScrapeFailuresFireWithoutSilentlyResolvingAnExistingFiringAlert()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-scrape-{Guid.NewGuid():N}";
        const string vhost = "/";

        await using var rabbit = E2ETestFixture.BuildRabbitMqContainer(RabbitMqUser, RabbitMqPassword);
        await rabbit.StartAsync(cancellationToken);
        var managementUri = new Uri($"http://{rabbit.Hostname}:{rabbit.GetMappedPublicPort(15672)}/");
        await E2ETestFixture.CreateQueueAsync(managementUri, queue, vhost, cancellationToken);
        await E2ETestFixture.PublishMessagesAsync(managementUri, queue, vhost, 1, cancellationToken);
        await E2ETestFixture.WaitForQueueConditionAsync(
            managementUri,
            queue,
            vhost,
            root => root.GetProperty("messages_ready").GetInt64() >= 1 && root.GetProperty("consumers").GetInt32() == 0,
            cancellationToken);

        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var channel = new FakeAlertChannel("fake");
        var overrides = new Dictionary<string, string?>
        {
            ["RABBITMQ_USER"] = RabbitMqUser,
            ["RABBITMQ_PASSWORD"] = RabbitMqPassword,
        };
        await using var factory = fixture.CreateFactory(managementUri, overrides, services =>
        {
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton(provider => E2EDispatcherTestSupport.BuildDispatcher(
                provider, new Dictionary<string, IAlertChannel> { ["fake"] = channel }));
        });
        using var client = factory.CreateClient();
        using var warmup = await client.GetAsync("/healthz", cancellationToken);
        warmup.EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<PollCoordinator>();
        var buffer = scope.ServiceProvider.GetRequiredService<NotificationBuffer>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<AlertDispatcher>();
        var alertRepository = scope.ServiceProvider.GetRequiredService<AlertRepository>();
        var backlogKey = $"no_consumer_backlog:{vhost}:{queue}";
        const string scrapeKey = "monitor_scrape_failed:cluster:cluster";

        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken)); // pending
        time.Advance(TimeSpan.FromMinutes(11));
        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken)); // firing
        var afterFiring = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.Equal("firing", afterFiring[backlogKey].State);
        var firingBatch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        await dispatcher.FlushBatchAsync(firingBatch, cancellationToken);
        Assert.Single(channel.SentTexts);

        await rabbit.StopAsync(cancellationToken);

        // default rule_scrape_fail_after is 3 consecutive failures.
        for (var i = 0; i < 3; i++)
        {
            var outcome = await coordinator.TriggerManualAsync(cancellationToken);
            Assert.NotNull(outcome);
            Assert.False(outcome!.Poll.Ok);
        }

        var afterFailures = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.True(afterFailures.TryGetValue(scrapeKey, out var scrapeAlert));
        Assert.Equal("firing", scrapeAlert!.State);

        // frozen evaluation must never silently resolve an already-firing, unrelated alert.
        Assert.True(afterFailures.TryGetValue(backlogKey, out var stillFiring));
        Assert.Equal("firing", stillFiring!.State);
        Assert.Null(stillFiring.ResolvedAt);

        var failureBatch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        var notified = Assert.Single(failureBatch);
        Assert.Equal("monitor_scrape_failed", notified.Alert.Rule);
        await dispatcher.FlushBatchAsync(failureBatch, cancellationToken);
        Assert.Equal(2, channel.SentTexts.Count); // the earlier backlog firing + this scrape failure only
    }
}

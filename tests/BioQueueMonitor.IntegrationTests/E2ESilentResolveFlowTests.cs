using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: a firing alert whose queue disappears from RabbitMQ (deleted) falls out of scope and
/// is resolved WITHOUT a notification — <c>AlertStateMachine</c>'s "out of scope resolves
/// silently" rule (a config/topology change must never page anyone), proven here through the
/// real poll cycle -&gt; rule engine -&gt; lifecycle coordinator -&gt; buffer/dispatcher pipeline
/// rather than the narrower state-machine unit test.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2ESilentResolveFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task QueueDeletionResolvesAFiringAlertWithoutAnyNewNotification()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-silent-{Guid.NewGuid():N}";
        var vhost = $"e2e-silent-vh-{Guid.NewGuid():N}";
        await E2ETestFixture.CreateVhostAsync(fixture.RabbitMqManagementUri, vhost, cancellationToken);
        await E2ETestFixture.CreateQueueAsync(fixture.RabbitMqManagementUri, queue, vhost, cancellationToken);
        await E2ETestFixture.PublishMessagesAsync(fixture.RabbitMqManagementUri, queue, vhost, 1, cancellationToken);
        await E2ETestFixture.WaitForQueueConditionAsync(
            fixture.RabbitMqManagementUri,
            queue,
            vhost,
            root => root.GetProperty("messages_ready").GetInt64() >= 1 && root.GetProperty("consumers").GetInt32() == 0,
            cancellationToken);

        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var channel = new FakeAlertChannel("fake");
        var overrides = new Dictionary<string, string?> { ["RABBITMQ_VHOSTS"] = vhost };
        await using var factory = fixture.CreateFactory(fixture.RabbitMqManagementUri, overrides, services =>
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
        var dedupKey = $"no_consumer_backlog:{vhost}:{queue}";

        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken)); // pending
        time.Advance(TimeSpan.FromMinutes(11));
        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken)); // firing
        Assert.Equal("firing", (await alertRepository.LoadActiveAsync(cancellationToken))[dedupKey].State);
        var firingBatch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        await dispatcher.FlushBatchAsync(firingBatch, cancellationToken);
        Assert.Single(channel.SentTexts);

        await E2ETestFixture.DeleteQueueAsync(fixture.RabbitMqManagementUri, queue, vhost, cancellationToken);
        // Queue deletion (unlike a stats-cache refresh) is a live topology change, but give
        // the management API a brief settle window before the next poll enumerates queues.
        await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);

        Assert.NotNull(await coordinator.TriggerManualAsync(cancellationToken));
        var afterDeletion = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.False(afterDeletion.ContainsKey(dedupKey)); // resolved => no longer "active"

        var history = await alertRepository.ListHistoryAsync(200, cancellationToken);
        var resolvedRow = Assert.Single(history, row => row.DedupKey == dedupKey);
        Assert.Equal("resolved", resolvedRow.State);
        Assert.NotNull(resolvedRow.ResolvedAt);

        var silentBatch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        Assert.Empty(silentBatch); // resolved silently: nothing was ever enqueued for this cycle
        Assert.Single(channel.SentTexts); // unchanged since the earlier firing notification
    }
}

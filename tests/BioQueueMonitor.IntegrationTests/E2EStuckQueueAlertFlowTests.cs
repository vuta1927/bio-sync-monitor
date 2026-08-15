using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: a queue with backlog and zero consumers travels the full production pipeline — real
/// Postgres + real RabbitMQ (Testcontainers) through <c>PollCycle</c> -&gt;
/// <c>QueueSelector</c>/<c>RuleEngine</c> -&gt; <c>AlertLifecycleCoordinator</c>/
/// <c>AlertStateMachine</c> -&gt; <c>NotificationBuffer</c>/<c>AlertDispatcher</c> -&gt; a fake
/// channel. Mirrors Python's tests/e2e/test_stuck_queue_alert_flow.py, extended to drive the
/// real wired object graph end to end instead of calling the repository/dispatcher directly.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2EStuckQueueAlertFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task StuckQueueGoesPendingThenFiresAndNotifiesAfterForMinutesElapses()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-stuck-{Guid.NewGuid():N}";
        var vhost = $"e2e-stuck-vh-{Guid.NewGuid():N}";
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

        var firstOutcome = await coordinator.TriggerManualAsync(cancellationToken);
        Assert.NotNull(firstOutcome);
        Assert.True(firstOutcome!.Poll.Ok);
        var afterFirstCycle = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.True(afterFirstCycle.TryGetValue(dedupKey, out var pending));
        Assert.Equal("pending", pending!.State);
        Assert.Equal(0, buffer.Count); // pending alerts never notify

        // default rule_no_consumer_for_minutes is 10; advance past it deterministically
        // instead of waiting on real wall-clock time.
        time.Advance(TimeSpan.FromMinutes(11));
        var secondOutcome = await coordinator.TriggerManualAsync(cancellationToken);
        Assert.NotNull(secondOutcome);

        var afterSecondCycle = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.True(afterSecondCycle.TryGetValue(dedupKey, out var firing));
        Assert.Equal("firing", firing!.State);

        var batch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        Assert.Single(batch);
        await dispatcher.FlushBatchAsync(batch, cancellationToken);

        var sent = Assert.Single(channel.SentTexts);
        Assert.Contains(queue, sent, StringComparison.Ordinal);

        var afterNotify = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.Equal(1, afterNotify[dedupKey].NotifyCount);
        Assert.NotNull(afterNotify[dedupKey].LastNotifiedAt);
    }
}

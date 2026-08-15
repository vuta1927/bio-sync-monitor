using System.Globalization;
using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: a DLQ-pattern-matching queue (default pattern <c>*.dlq</c>) that accumulates
/// messages across two poll cycles produces an immediately-firing <c>dlq_growth</c> alert
/// (event rule: no "for" duration) with the observed delta, delivered to a fake channel
/// through the real dispatcher. Mirrors Python's tests/e2e/test_dlq_alert_flow.py.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2EDlqAlertFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task DlqGrowthAcrossTwoPollCyclesFiresImmediatelyWithDeltaAndNotifies()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-dlq-{Guid.NewGuid():N}.dlq";
        var vhost = $"e2e-dlq-vh-{Guid.NewGuid():N}";
        await E2ETestFixture.CreateVhostAsync(fixture.RabbitMqManagementUri, vhost, cancellationToken);
        await E2ETestFixture.CreateQueueAsync(fixture.RabbitMqManagementUri, queue, vhost, cancellationToken);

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
        var dedupKey = $"dlq_growth:{vhost}:{queue}";

        // Cycle #1 only establishes the queue_state baseline: dlq_growth needs a *previous*
        // sample to compute a delta, so no alert can exist yet after this cycle.
        var baseline = await coordinator.TriggerManualAsync(cancellationToken);
        Assert.NotNull(baseline);
        Assert.DoesNotContain(dedupKey, (await alertRepository.LoadActiveAsync(cancellationToken)).Keys);

        await E2ETestFixture.PublishMessagesAsync(fixture.RabbitMqManagementUri, queue, vhost, 3, cancellationToken);
        await E2ETestFixture.WaitForQueueConditionAsync(
            fixture.RabbitMqManagementUri, queue, vhost,
            root => root.GetProperty("messages").GetInt64() >= 3, cancellationToken);

        time.Advance(TimeSpan.FromSeconds(30));
        var growthOutcome = await coordinator.TriggerManualAsync(cancellationToken);
        Assert.NotNull(growthOutcome);

        var active = await alertRepository.LoadActiveAsync(cancellationToken);
        Assert.True(active.TryGetValue(dedupKey, out var alert));
        Assert.Equal("firing", alert!.State); // dlq_growth is an event rule: fires immediately
        Assert.Equal(3L, alert.EventTotal);

        var batch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        Assert.Single(batch);
        await dispatcher.FlushBatchAsync(batch, cancellationToken);

        var sent = Assert.Single(channel.SentTexts);
        Assert.Contains(queue, sent, StringComparison.Ordinal);
        Assert.Contains(
            $"+{alert.EventTotal.ToString(CultureInfo.InvariantCulture)} msg", sent, StringComparison.Ordinal);
    }
}

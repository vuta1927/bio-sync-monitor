using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: <c>AlertDispatcher</c> fans a batch out to every enabled channel concurrently and
/// isolates per-channel failures — one channel throwing on every attempt must never block or
/// suppress delivery on another, and <c>TouchNotifiedAsync</c> still runs because at least one
/// channel succeeded. Proves this phase-04 contract holds when wired through the real DI
/// graph (real config provider, real Postgres-backed <c>AlertRepository</c>/audit) rather than
/// the narrower in-memory fakes in AlertDispatcherTests.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2EPartialChannelFailureFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task OneFailingChannelNeverBlocksAnotherSucceedingChannelAndTouchNotifiedStillFires()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-partial-{Guid.NewGuid():N}";
        const string vhost = "/";

        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var failing = new FakeAlertChannel("failing") { FailAlways = true };
        var succeeding = new FakeAlertChannel("succeeding");
        await using var factory = fixture.CreateFactory(fixture.RabbitMqManagementUri, configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton(provider => E2EDispatcherTestSupport.BuildDispatcher(
                provider,
                new Dictionary<string, IAlertChannel> { ["failing"] = failing, ["succeeding"] = succeeding }));
        });
        using var client = factory.CreateClient();
        using var warmup = await client.GetAsync("/healthz", cancellationToken);
        warmup.EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var alertRepository = scope.ServiceProvider.GetRequiredService<AlertRepository>();
        var buffer = scope.ServiceProvider.GetRequiredService<NotificationBuffer>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<AlertDispatcher>();

        var now = time.GetUtcNow();
        var row = new AlertRow(
            null,
            $"no_consumer_backlog:{vhost}:{queue}",
            "no_consumer_backlog",
            vhost,
            queue,
            "firing",
            "critical",
            now,
            now,
            now,
            null,
            null,
            0,
            0,
            "{}",
            "{\"messages_ready\":9,\"consumers\":0}");
        var alertId = await alertRepository.InsertAsync(row, cancellationToken);
        await buffer.EnqueueAsync(
            [new Notification(NotificationKind.Firing, row with { Id = alertId })], cancellationToken);

        var batch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        var dispatched = await dispatcher.FlushBatchAsync(batch, cancellationToken);

        Assert.Equal(1, dispatched);
        Assert.True(failing.AttemptCount > 0); // it was tried
        Assert.Empty(failing.SentTexts); // every attempt threw, so nothing "sent"
        Assert.Single(succeeding.SentTexts); // unaffected by the other channel's failure

        var reloaded = (await alertRepository.LoadActiveAsync(cancellationToken))[row.DedupKey];
        Assert.NotNull(reloaded.LastNotifiedAt); // TouchNotifiedAsync still ran: >= 1 channel succeeded
        Assert.Equal(1, reloaded.NotifyCount);
    }
}

using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// E2E: an alert that reached "firing" but was never notified (<c>last_notified_at IS
/// NULL</c> — simulating a crash between the state transition and the dispatcher's flush)
/// gets picked up and redelivered by <c>AlertLifecycleCoordinator.ReconcileUnnotifiedOnStartupAsync</c>
/// (the phase-04 startup-reconciliation fix) on the next process start. Drives the real
/// coordinator against a real Postgres row through the real buffer/dispatcher, not the
/// narrower in-memory-fake unit test in DispatcherWorkerTests.
/// </summary>
[Collection(nameof(E2EFlowTestGroup))]
public sealed class E2ERestartReconciliationFlowTests(E2ETestFixture fixture)
{
    [Fact]
    public async Task StartupReconciliationRedeliversAFiringAlertThatWasNeverNotifiedBeforeACrash()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var queue = $"e2e-restart-{Guid.NewGuid():N}";
        const string vhost = "/";

        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var channel = new FakeAlertChannel("fake");
        await using var factory = fixture.CreateFactory(fixture.RabbitMqManagementUri, configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton(provider => E2EDispatcherTestSupport.BuildDispatcher(
                provider, new Dictionary<string, IAlertChannel> { ["fake"] = channel }));
        });
        using var client = factory.CreateClient();
        using var warmup = await client.GetAsync("/healthz", cancellationToken);
        warmup.EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var alertRepository = scope.ServiceProvider.GetRequiredService<AlertRepository>();
        var coordinator = scope.ServiceProvider.GetRequiredService<AlertLifecycleCoordinator>();
        var buffer = scope.ServiceProvider.GetRequiredService<NotificationBuffer>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<AlertDispatcher>();

        // Simulates the crash-recovery state directly at the persistence layer: an alert that
        // reached "firing" but the process died before the dispatcher's flush ever ran, so
        // last_notified_at is still NULL — this is what
        // ReconcileUnnotifiedOnStartupAsync exists to find and redeliver.
        var now = time.GetUtcNow();
        var crashedRow = new AlertRow(
            null,
            $"no_consumer_backlog:{vhost}:{queue}",
            "no_consumer_backlog",
            vhost,
            queue,
            "firing",
            "critical",
            now.AddMinutes(-15),
            now.AddMinutes(-5),
            now.AddMinutes(-1),
            null,
            null,
            0,
            0,
            "{}",
            "{\"messages_ready\":7,\"consumers\":0}");
        var alertId = await alertRepository.InsertAsync(crashedRow, cancellationToken);

        await coordinator.ReconcileUnnotifiedOnStartupAsync(cancellationToken);
        var batch = await buffer.SnapshotIfDueAsync(true, 0, 0, cancellationToken);
        var notification = Assert.Single(batch);
        Assert.Equal(alertId, notification.Alert.Id);
        Assert.Equal(NotificationKind.Firing, notification.Kind);

        await dispatcher.FlushBatchAsync(batch, cancellationToken);

        var sent = Assert.Single(channel.SentTexts);
        Assert.Contains(queue, sent, StringComparison.Ordinal);

        var reloaded = (await alertRepository.LoadActiveAsync(cancellationToken))[crashedRow.DedupKey];
        Assert.NotNull(reloaded.LastNotifiedAt);
        Assert.Equal(1, reloaded.NotifyCount);
    }
}

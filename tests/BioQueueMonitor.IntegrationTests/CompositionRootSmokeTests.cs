using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

public sealed class CompositionRootSmokeTests
{
    [Fact]
    public async Task HealthEndpointIsPublicAndHealthy()
    {
        await using var factory = CreateFactory();

        using var client = factory.CreateClient();
        using var response = await client.GetAsync(
            "/healthz",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TestHostDoesNotRegisterMonitorWorker()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        _ = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        var hostedServices = factory.Services.GetServices<IHostedService>();
        Assert.DoesNotContain(
            hostedServices,
            service => service.GetType().FullName == "BioQueueMonitor.Workers.WorkerPlaceholder");
    }

    [Fact]
    public async Task AlertAndPollingObjectGraphResolveWithoutHostedServicesRunning()
    {
        // Workers:Enabled=false in CreateFactory() keeps PollWorker/DispatcherWorker/etc from
        // actually starting (no live RabbitMQ/Postgres in this test), but every other
        // singleton in their dependency graph is still registered and must resolve cleanly —
        // this is the regression guard for the phase-04 DI wiring (AlertDispatcher's channel
        // factory, PollCoordinator's alert-lifecycle hookup, TestSender).
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        _ = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider;

        Assert.NotNull(provider.GetRequiredService<BioQueueMonitor.Alerts.AlertDispatcher>());
        Assert.NotNull(provider.GetRequiredService<BioQueueMonitor.Alerts.AlertLifecycleCoordinator>());
        Assert.NotNull(provider.GetRequiredService<BioQueueMonitor.Alerts.TestSender>());
        Assert.NotNull(provider.GetRequiredService<BioQueueMonitor.Polling.PollCoordinator>());
    }

    private static WebApplicationFactory<Program> CreateFactory()
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["DATABASE_URL"] = "Host=synthetic.invalid;Database=monitor",
                        ["RABBITMQ_MGMT_URL"] = "https://rabbitmq.synthetic.invalid",
                        ["RABBITMQ_PASSWORD"] = "synthetic-password",
                        ["DASHBOARD_PASSWORD"] = "synthetic-dashboard-password",
                        ["Workers:Enabled"] = "false",
                    });
                });
            });
    }
}

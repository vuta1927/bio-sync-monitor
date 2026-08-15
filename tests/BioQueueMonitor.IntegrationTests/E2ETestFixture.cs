using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BioQueueMonitor.Data;
using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

[CollectionDefinition(nameof(E2EFlowTestGroup))]
public sealed class E2EFlowTestGroup : ICollectionFixture<E2ETestFixture>;

/// <summary>
/// Shared Postgres + RabbitMQ Testcontainers infrastructure backing the phase-06 cross-layer
/// E2E scenarios (stuck queue, DLQ growth, restart reconciliation, runtime config change,
/// silent resolve, override, partial channel failure — scrape-freeze uses its own dedicated,
/// stoppable RabbitMQ container instead of this shared one). Tests in
/// <see cref="E2EFlowTestGroup"/> run sequentially (xUnit collection semantics), which is
/// required anyway because <c>PollAdvisoryLock</c> takes a single fixed Postgres advisory
/// lock key shared by every <see cref="WebApplicationFactory{Program}"/> pointed at this
/// container. Each test uses a randomly-suffixed queue name so state never crosses between
/// scenarios despite the shared database/broker.
/// </summary>
public sealed class E2ETestFixture : IAsyncLifetime
{
    private const string RabbitMqUser = "monitor";
    private const string RabbitMqPassword = "synthetic-rabbit-password";
    public const string DashboardPassword = "synthetic-dashboard-password";

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public RabbitMqContainer RabbitMq { get; } = BuildRabbitMqContainer(RabbitMqUser, RabbitMqPassword);

    public string ConnectionString { get; private set; } = string.Empty;

    public Uri RabbitMqManagementUri =>
        new($"http://{RabbitMq.Hostname}:{RabbitMq.GetMappedPublicPort(15672)}/");

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), RabbitMq.StartAsync());
        ConnectionString = postgres.GetConnectionString();
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync(CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await postgres.DisposeAsync();
        await RabbitMq.DisposeAsync();
    }

    /// <summary>Builds an unstarted RabbitMQ management-plugin container using the same image
    /// and readiness wait strategy as <see cref="RabbitMq"/>. Exposed so the scrape-freeze
    /// scenario can own a dedicated, independently stoppable broker instead of disrupting the
    /// container shared by every other test in this collection.</summary>
    internal static RabbitMqContainer BuildRabbitMqContainer(string user, string password) =>
        new RabbitMqBuilder("rabbitmq:4.1-management-alpine")
            .WithUsername(user)
            .WithPassword(password)
            .WithPortBinding(15672, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                .ForPort(15672)
                .ForPath("/api/health/checks/alarms")
                .WithBasicAuthentication(user, password)))
            .Build();

    /// <summary>Builds a <see cref="WebApplicationFactory{Program}"/> wired to this fixture's
    /// Postgres container and to <paramref name="managementUri"/> (the shared broker by
    /// default, or a scenario-owned dedicated one). <paramref name="configureServices"/> lets
    /// callers swap in a <see cref="Microsoft.Extensions.Time.Testing.FakeTimeProvider"/> and/or
    /// a fake-channel <c>AlertDispatcher</c> via <see cref="E2EDispatcherTestSupport"/> — the
    /// WebApplicationFactory-replaces-external-channels-and-hosted-scheduling-with-fakes
    /// pattern this phase requires. <c>Workers:Enabled=false</c> keeps the real
    /// PollWorker/DispatcherWorker/RetentionWorker tick loops from racing the test's manual
    /// driving of <c>PollCoordinator</c>/<c>NotificationBuffer</c>/<c>AlertDispatcher</c>.</summary>
    public WebApplicationFactory<Program> CreateFactory(
        Uri managementUri,
        IDictionary<string, string?>? overrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = ConnectionString,
            ["RABBITMQ_MGMT_URL"] = managementUri.ToString(),
            ["RABBITMQ_USER"] = RabbitMqUser,
            ["RABBITMQ_PASSWORD"] = RabbitMqPassword,
            ["DASHBOARD_PASSWORD"] = DashboardPassword,
            ["POLL_TIMEOUT_SECONDS"] = "5",
            ["Workers:Enabled"] = "false",
        };
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            if (configureServices is not null)
            {
                builder.ConfigureTestServices(configureServices);
            }
        });
    }

    public static HttpClient CreateManagementHttpClient(
        Uri managementUri, string user = RabbitMqUser, string password = RabbitMqPassword)
    {
        var client = new HttpClient { BaseAddress = managementUri };
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", encoded);
        return client;
    }

    /// <summary>Creates a dedicated vhost and grants the management user full permissions on
    /// it. Scenarios that share the fixture's RabbitMQ broker use a fresh, randomly-named
    /// vhost per test (combined with a <c>RABBITMQ_VHOSTS</c> factory override) instead of the
    /// default "/" vhost — otherwise queues/backlog left behind by one test would still be
    /// enumerated by every later test's poll cycle (RabbitMQ's queue list has no per-test
    /// scoping of its own), silently promoting other tests' pending alerts to firing and
    /// polluting notification-count assertions.</summary>
    public static async Task CreateVhostAsync(Uri managementUri, string vhost, CancellationToken cancellationToken)
    {
        using var client = CreateManagementHttpClient(managementUri);
        using var vhostResponse = await client.PutAsync(
            $"api/vhosts/{Uri.EscapeDataString(vhost)}", content: null, cancellationToken);
        vhostResponse.EnsureSuccessStatusCode();

        using var permissionsContent = new StringContent(
            "{\"configure\":\".*\",\"write\":\".*\",\"read\":\".*\"}", Encoding.UTF8, "application/json");
        using var permissionsResponse = await client.PutAsync(
            $"api/permissions/{Uri.EscapeDataString(vhost)}/{RabbitMqUser}", permissionsContent, cancellationToken);
        permissionsResponse.EnsureSuccessStatusCode();
    }

    public static async Task CreateQueueAsync(
        Uri managementUri, string queue, string vhost, CancellationToken cancellationToken)
    {
        using var client = CreateManagementHttpClient(managementUri);
        using var content = new StringContent(
            "{\"durable\":false,\"auto_delete\":false,\"arguments\":{}}", Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(
            $"api/queues/{Uri.EscapeDataString(vhost)}/{Uri.EscapeDataString(queue)}", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public static async Task DeleteQueueAsync(
        Uri managementUri, string queue, string vhost, CancellationToken cancellationToken)
    {
        using var client = CreateManagementHttpClient(managementUri);
        using var response = await client.DeleteAsync(
            $"api/queues/{Uri.EscapeDataString(vhost)}/{Uri.EscapeDataString(queue)}", cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Publishes <paramref name="count"/> messages to <paramref name="queue"/> via
    /// the management API's default-exchange publish endpoint (no AMQP client dependency
    /// needed) and leaves them unconsumed.</summary>
    public static async Task PublishMessagesAsync(
        Uri managementUri, string queue, string vhost, int count, CancellationToken cancellationToken)
    {
        using var client = CreateManagementHttpClient(managementUri);
        for (var i = 0; i < count; i++)
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    properties = new { },
                    routing_key = queue,
                    payload = $"e2e-{Guid.NewGuid():N}",
                    payload_encoding = "string",
                }),
                Encoding.UTF8,
                "application/json");
            using var response = await client.PostAsync(
                $"api/exchanges/{Uri.EscapeDataString(vhost)}/amq.default/publish", content, cancellationToken);
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Polls the management API directly (bypassing the app under test) until the
    /// queue's cached counters satisfy <paramref name="predicate"/>. The management plugin
    /// refreshes queue/message-stats counters on its own periodic collection interval
    /// (several seconds by default), so an action like publish is not immediately visible —
    /// this makes scenario setup deterministic instead of relying on a fixed sleep.</summary>
    public static async Task WaitForQueueConditionAsync(
        Uri managementUri,
        string queue,
        string vhost,
        Func<JsonElement, bool> predicate,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        using var client = CreateManagementHttpClient(managementUri);
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            using var response = await client.GetAsync(
                $"api/queues/{Uri.EscapeDataString(vhost)}/{Uri.EscapeDataString(queue)}", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(cancellationToken));
                try
                {
                    if (predicate(document.RootElement.Clone()))
                    {
                        return;
                    }
                }
                catch (KeyNotFoundException)
                {
                    // A freshly created/published-to queue's management-plugin stats (e.g.
                    // messages_ready/consumers) may not be populated on the very first poll
                    // yet — treat a missing field the same as "condition not yet met" and
                    // keep retrying until the deadline instead of failing the whole wait.
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"queue '{queue}' did not reach the expected state within timeout");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
        }
    }
}

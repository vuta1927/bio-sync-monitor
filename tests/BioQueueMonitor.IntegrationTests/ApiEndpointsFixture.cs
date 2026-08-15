using System.Net.Http.Headers;
using System.Text;
using BioQueueMonitor.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

[CollectionDefinition(nameof(ApiEndpointsTestGroup))]
public sealed class ApiEndpointsTestGroup : ICollectionFixture<ApiEndpointsFixture>;

/// <summary>
/// Shared Postgres testcontainer + migration run for the phase-05 API/auth HTTP-level tests.
/// Migrations run once against the container; each `WebApplicationFactory` created from
/// <see cref="CreateFactory"/> points at the same connection string so seeded rows are visible
/// across every test in the collection (tests must use distinct vhost/queue/rule identifiers
/// to avoid interfering with each other, since the container is shared for the whole class).
/// </summary>
public sealed class ApiEndpointsFixture : IAsyncLifetime
{
    public const string DashboardUser = "admin";
    public const string DashboardPassword = "synthetic-dashboard-password";

    // Loopback port nothing listens on: RabbitMq calls fail fast with "connection refused"
    // instead of hanging, so poll-now's failure path (Ok=false, Error set) resolves quickly.
    private const string UnreachableManagementUrl = "http://127.0.0.1:1";

    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString { get; private set; } = string.Empty;

    public ValueTask InitializeAsync() => InitializeCoreAsync();

    public async ValueTask DisposeAsync() => await container.DisposeAsync();

    public WebApplicationFactory<Program> CreateFactory(IDictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = ConnectionString,
            ["RABBITMQ_MGMT_URL"] = UnreachableManagementUrl,
            ["RABBITMQ_PASSWORD"] = "synthetic-rabbit-password",
            ["DASHBOARD_USER"] = DashboardUser,
            ["DASHBOARD_PASSWORD"] = DashboardPassword,
            ["POLL_TIMEOUT_SECONDS"] = "2",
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
        });
    }

    public static HttpClient AddBasicAuth(HttpClient client, string user, string password)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        return client;
    }

    private async ValueTask InitializeCoreAsync()
    {
        await container.StartAsync();
        ConnectionString = container.GetConnectionString();
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync(CancellationToken.None);
    }
}

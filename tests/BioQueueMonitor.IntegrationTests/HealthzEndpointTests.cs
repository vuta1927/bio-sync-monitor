using System.Net;
using System.Text.Json;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// DB-readiness parity for `GET /healthz` — ported from `healthz()` in `app/main.py` /
/// `tests/test_health_endpoint.py::test_healthz_ok_without_lifespan`. Always public, always 200,
/// and reports the real Postgres connectivity state rather than the generic "Healthy" text the
/// default ASP.NET Core health-check middleware would emit — closes DEV-002 in the deviation
/// ledger (readiness previously ignored DB connectivity entirely).
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class HealthzEndpointTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task HealthzReportsOkAndDatabaseOkAgainstLiveDatabase()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("ok", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("ok", document.RootElement.GetProperty("database").GetString());
    }

    [Fact]
    public async Task HealthzReportsDegradedWhenDatabaseIsUnreachable()
    {
        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "Host=127.0.0.1;Port=1;Database=unreachable;Username=u;Password=p",
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("error", document.RootElement.GetProperty("database").GetString());
    }

    [Fact]
    public async Task HealthzNeverRequiresAuthEvenWithDashboardAuthEnabled()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `app/web/auth.py` / `tests/test_web_auth.py`: router-level Basic auth
/// applied to the whole `/api` group, `/healthz` always public, generic 401 on any credential
/// mismatch (no username-vs-password leak), and full bypass when dashboard auth is disabled.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiAuthenticationTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task NoCredentialsReturnsUnauthorizedWithChallengeHeader()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/queues", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            "Basic realm=\"bio-queue-monitor\"",
            response.Headers.WwwAuthenticate.Single().ToString());
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"detail\":\"Unauthorized\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongPasswordReturnsGenericUnauthorized()
    {
        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, "wrong-password");

        using var response = await client.GetAsync("/api/queues", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("user", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WrongUsernameReturnsUnauthorized()
    {
        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), "nobody", ApiEndpointsFixture.DashboardPassword);

        using var response = await client.GetAsync("/api/queues", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CorrectCredentialsReturnsOk()
    {
        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.GetAsync("/api/queues", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AuthDisabledBypassesCheckEntirely()
    {
        await using var factory = fixture.CreateFactory(
            new Dictionary<string, string?> { ["DASHBOARD_AUTH_ENABLED"] = "false" });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/queues", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HealthzNeverRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AlertsEndpointAlsoRequiresAuth()
    {
        // Confirms the group-level filter, not a per-route dependency, is what protects
        // endpoints — a second route mapped under the same group must also 401 unattended.
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/alerts", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

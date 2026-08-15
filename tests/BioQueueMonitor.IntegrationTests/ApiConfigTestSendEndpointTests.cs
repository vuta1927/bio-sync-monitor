using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `test_connection()` / `test_message()` in `app/web/routes_config.py`:
/// readable (non-stack-trace) failure text, per-endpoint cooldown 429s, unknown-channel 404, and
/// auth. The fixture points `RABBITMQ_MGMT_URL` at an unreachable loopback port (see
/// `ApiEndpointsFixture`), so `test-connection` always exercises the failure branch here — that's
/// still sufficient to prove the endpoint's error-mapping and cooldown contract. `test-message`
/// is exercised with no `target_override`, which resolves inside `TestSender` before any real
/// network call to Telegram/SMTP (see `TestSenderTests` for that unit-level coverage) — enough to
/// prove this endpoint's own wiring (auth, actor, 404/429, response shape) without depending on
/// live external services in CI.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiConfigTestSendEndpointTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task TestConnectionFailureIsReadableNotAStackTrace()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsync(
            "/api/config/test-connection", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        var error = root.GetProperty("error").GetString();
        Assert.False(string.IsNullOrEmpty(error));
        Assert.DoesNotContain("Traceback", error, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionSecondCallWithinCooldownReturns429()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var first = await client.PostAsync(
            "/api/config/test-connection", content: null, TestContext.Current.CancellationToken);
        using var second = await client.PostAsync(
            "/api/config/test-connection", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task TestConnectionRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(
            "/api/config/test-connection", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TestMessageUnknownChannelReturns404()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/config/test-message",
            new { channel = "carrier-pigeon" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TestMessageWithoutTargetOverrideReturnsOkFalseWithoutContactingChannel()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/config/test-message",
            new { channel = "telegram" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task TestMessageSecondCallWithinCooldownReturns429()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);
        var body = new { channel = "telegram" };

        using var first = await client.PostAsJsonAsync(
            "/api/config/test-message", body, TestContext.Current.CancellationToken);
        using var second = await client.PostAsJsonAsync(
            "/api/config/test-message", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task TestMessageCooldownIsPerChannelNotGlobal()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var telegram = await client.PostAsJsonAsync(
            "/api/config/test-message", new { channel = "telegram" }, TestContext.Current.CancellationToken);
        using var smtp = await client.PostAsJsonAsync(
            "/api/config/test-message", new { channel = "smtp" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, telegram.StatusCode);
        Assert.Equal(HttpStatusCode.OK, smtp.StatusCode);
    }

    [Fact]
    public async Task TestMessageRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/config/test-message", new { channel = "telegram" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// Parity for `tests/test_config_endpoints.py::test_test_connection_logs_actor` — proves the
    /// acting operator lands in the audit log line (`LogTestConnectionTriggered` in
    /// `ConfigTestEndpoints.cs`), not just that the request is accepted.
    /// </summary>
    [Fact]
    public async Task TestConnectionLogsTriggeringActor()
    {
        var capture = new TestLogCapture();
        await using var factory = fixture.CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(capture)));
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsync(
            "/api/config/test-connection", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(
            capture.Messages, message => message.Contains(ApiEndpointsFixture.DashboardUser, StringComparison.Ordinal));
    }

    private static HttpClient AuthorizedClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory) =>
        ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);
}

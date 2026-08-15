using System.Net;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for the six Razor Pages ported from `app/web/templates/*.html`: auth
/// boundary (200 authenticated / 401 unauthenticated, matching
/// <see cref="ApiAuthenticationTests"/>), required DOM selectors from
/// `contracts/ui/required-selectors.json` present in rendered HTML, and the config page's
/// secret-leak guarantee mirroring
/// `tests/test_config_secret_leak.py::test_config_page_html_never_contains_secret_values`.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class RazorPagesTests(ApiEndpointsFixture fixture)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/queues")]
    [InlineData("/dlq")]
    [InlineData("/alerts")]
    [InlineData("/reports")]
    [InlineData("/config")]
    public async Task AuthenticatedRequestReturnsOk(string route)
    {
        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/queues")]
    [InlineData("/dlq")]
    [InlineData("/alerts")]
    [InlineData("/reports")]
    [InlineData("/config")]
    public async Task UnauthenticatedRequestReturnsUnauthorized(string route)
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OverviewPageContainsRequiredSelectors()
    {
        var html = await GetAuthenticatedHtmlAsync("/");
        AssertContainsIds(html, "poll-now-btn", "queue-table-container", "queue-table");
    }

    [Fact]
    public async Task QueuesPageContainsRequiredSelectors()
    {
        var html = await GetAuthenticatedHtmlAsync("/queues");
        AssertContainsIds(html, "queue-filter", "queue-table-container", "queue-table");
    }

    [Fact]
    public async Task ConfigPageContainsRequiredSelectors()
    {
        var html = await GetAuthenticatedHtmlAsync("/config");
        AssertContainsIds(
            html,
            "config-root", "preview-strip", "preview-text",
            "test-connection-btn", "test-connection-result",
            "test-telegram-btn", "test-telegram-result",
            "test-smtp-btn", "test-smtp-result",
            "override-table", "add-override-btn",
            "save-bar", "save-btn", "discard-btn");
    }

    [Fact]
    public async Task ConfigPageReferencesRequiredAssets()
    {
        var html = await GetAuthenticatedHtmlAsync("/config");
        Assert.Contains("/app.css", html, StringComparison.Ordinal);
        Assert.Contains("/config.js", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigPageNeverContainsSecretValues()
    {
        const string RabbitMarker = "synthetic-marker-rmq-password-leak-check";
        const string TelegramMarker = "synthetic-marker-telegram-token-leak-check";
        // Also covers `tests/security/test_no_secret_leakage.py::test_smtp_password_never_in_config_page_html`
        // — SMTP wasn't part of the original rabbit/telegram marker set.
        const string SmtpMarker = "synthetic-marker-smtp-password-leak-check";

        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            ["RABBITMQ_PASSWORD"] = RabbitMarker,
            ["TELEGRAM_BOT_TOKEN"] = TelegramMarker,
            ["SMTP_PASSWORD"] = SmtpMarker,
        });
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.GetAsync("/config", TestContext.Current.CancellationToken);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(RabbitMarker, html, StringComparison.Ordinal);
        Assert.DoesNotContain(TelegramMarker, html, StringComparison.Ordinal);
        Assert.DoesNotContain(SmtpMarker, html, StringComparison.Ordinal);
    }

    private async Task<string> GetAuthenticatedHtmlAsync(string route)
    {
        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    private static void AssertContainsIds(string html, params string[] ids)
    {
        foreach (var id in ids)
        {
            Assert.Contains($"id=\"{id}\"", html, StringComparison.Ordinal);
        }
    }
}

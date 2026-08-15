using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BioQueueMonitor.Alerts.Channels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `tests/test_config_endpoints.py::test_test_message_delivers_using_unsaved_target`
/// — proves POST /api/config/test-message actually uses the UNSAVED `target_override` from the
/// request body (not the stored runtime config's recipient), by substituting an in-memory
/// <see cref="ISmtpTransport"/> in the test host and inspecting the recipient the endpoint's
/// wiring (`ConfigTestEndpoints.PostTestMessageAsync`) actually sent to.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiConfigTestMessageTargetOverrideTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task TestMessageDeliversUsingUnsavedTargetOverrideNotStoredConfig()
    {
        var transport = new CapturingSmtpTransport();
        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            // SmtpFrom must be a parseable address for MimeMessage construction; smtp_to is
            // deliberately left unset so a captured recipient can only have come from the
            // request body's target_override, never a stored/env default.
            ["SMTP_FROM"] = "alerts@example.com",
        }).WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<ISmtpTransport>(transport)));
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.PostAsJsonAsync(
            "/api/config/test-message",
            new { channel = "smtp", target_override = "unsaved-recipient@example.com" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.NotNull(transport.LastRequest);
        var recipient = Assert.Single(transport.LastRequest!.Message.To);
        Assert.Contains("unsaved-recipient@example.com", recipient.ToString(), StringComparison.Ordinal);
    }

    private sealed class CapturingSmtpTransport : ISmtpTransport
    {
        public SmtpSendRequest? LastRequest { get; private set; }

        public Task SendAsync(SmtpSendRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.CompletedTask;
        }
    }
}

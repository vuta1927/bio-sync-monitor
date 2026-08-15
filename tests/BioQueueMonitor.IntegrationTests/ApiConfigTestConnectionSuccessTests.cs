using System.Net;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using Testcontainers.RabbitMq;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `tests/test_config_endpoints.py::test_test_connection_ok` — the
/// success path of POST /api/config/test-connection. <see cref="ApiConfigTestSendEndpointTests"/>
/// only exercises the failure branch (the shared fixture points `RABBITMQ_MGMT_URL` at an
/// unreachable loopback port), so this suite spins its own live RabbitMQ management API via
/// Testcontainers (same pattern as <c>RabbitMqLiveTests</c>) and overrides the connection
/// settings to prove the endpoint's success-response shape.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiConfigTestConnectionSuccessTests(ApiEndpointsFixture fixture)
{
    private const string RabbitMqUser = "monitor";
    private const string RabbitMqPassword = "synthetic-password";

    [Fact]
    public async Task TestConnectionAgainstLiveRabbitMqReturnsOkWithVersionInfo()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var rabbitMq = new RabbitMqBuilder("rabbitmq:4.1-management-alpine")
            .WithUsername(RabbitMqUser)
            .WithPassword(RabbitMqPassword)
            .WithPortBinding(15672, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                .ForPort(15672)
                .ForPath("/api/health/checks/alarms")
                .WithBasicAuthentication(RabbitMqUser, RabbitMqPassword)))
            .Build();
        await rabbitMq.StartAsync(cancellationToken);

        var managementUrl = $"http://{rabbitMq.Hostname}:{rabbitMq.GetMappedPublicPort(15672)}/";
        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            ["RABBITMQ_MGMT_URL"] = managementUrl,
            ["RABBITMQ_USER"] = RabbitMqUser,
            ["RABBITMQ_PASSWORD"] = RabbitMqPassword,
        });
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.PostAsync(
            "/api/config/test-connection", content: null, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("rabbitmq_version").GetString()));
    }
}

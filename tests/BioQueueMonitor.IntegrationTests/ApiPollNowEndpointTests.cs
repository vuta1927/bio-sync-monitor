using System.Net;
using System.Text.Json;
using BioQueueMonitor.Polling;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `api_poll_now()` in `app/web/routes_api.py`: response shape on
/// success, 409 while a cycle is in flight, and actor-audit logging (verified indirectly here
/// via the 200 response — the log line itself is exercised by unit tests around the handler's
/// `LoggerMessage`; this suite proves the HTTP contract).
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiPollNowEndpointTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task PollNowReturnsResultShapeWhenRabbitMqIsUnreachable()
    {
        // The fixture points RABBITMQ_MGMT_URL at a loopback port nothing listens on, so the
        // poll cycle fails fast inside PollCycle.ExecuteAsync's catch block — Ok=false with a
        // populated Error, not an exception. That still proves the endpoint maps
        // PollCycleOutcome -> {ok, queue_count, error} with a 200 status.
        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.PostAsync(
            "/api/poll-now", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(0, document.RootElement.GetProperty("queue_count").GetInt32());
        Assert.False(string.IsNullOrEmpty(document.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task PollNowReturns409WhileAdvisoryLockIsHeldByAnotherHolder()
    {
        // Deterministic 409 without racing real requests: hold the exact Postgres advisory
        // lock key PollCoordinator/PollAdvisoryLock uses (internal, exposed via
        // InternalsVisibleTo) from a separate session, so TryAcquireAsync inside the endpoint's
        // poll cycle reliably fails before it ever reaches RabbitMq.
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var lockHolder = NpgsqlDataSource.Create(fixture.ConnectionString);
        await using var lockConnection = await lockHolder.OpenConnectionAsync(cancellationToken);
        var acquired = await lockConnection.QuerySingleAsync<bool>(new CommandDefinition(
            "SELECT pg_try_advisory_lock(@lockId)",
            new { lockId = PollAdvisoryLock.LockId },
            cancellationToken: cancellationToken));
        Assert.True(acquired, "test setup must hold the lock before asserting the 409 path");

        try
        {
            await using var factory = fixture.CreateFactory();
            using var client = ApiEndpointsFixture.AddBasicAuth(
                factory.CreateClient(),
                ApiEndpointsFixture.DashboardUser,
                ApiEndpointsFixture.DashboardPassword);

            using var response = await client.PostAsync("/api/poll-now", content: null, cancellationToken);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        finally
        {
            await lockConnection.ExecuteAsync(new CommandDefinition(
                "SELECT pg_advisory_unlock(@lockId)",
                new { lockId = PollAdvisoryLock.LockId },
                cancellationToken: CancellationToken.None));
        }
    }

    [Fact]
    public async Task PollNowRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(
            "/api/poll-now", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// Parity for `tests/test_api_endpoints.py::test_poll_now_logs_actor` — proves the acting
    /// operator actually lands in the audit log line (`LogManualPollTriggered` in
    /// `PollEndpoints.cs`), not just that the endpoint returns 200.
    /// </summary>
    [Fact]
    public async Task PollNowLogsTriggeringActor()
    {
        var capture = new TestLogCapture();
        await using var factory = fixture.CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(capture)));
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.PostAsync(
            "/api/poll-now", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(
            capture.Messages, message => message.Contains(ApiEndpointsFixture.DashboardUser, StringComparison.Ordinal));
    }
}

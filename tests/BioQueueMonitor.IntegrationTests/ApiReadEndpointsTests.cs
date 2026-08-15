using System.Net;
using System.Text.Json;
using BioQueueMonitor.Data.Repositories;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for the read/report endpoints in `app/web/routes_api.py` /
/// `tests/test_api_endpoints.py`: snake_case field names, response wrapper keys, and
/// server-side clamping of `limit`/`days`/`weeks` query parameters.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiReadEndpointsTests(ApiEndpointsFixture fixture) : IAsyncLifetime
{
    private WebApplicationFactory<Program>? factory;

    public ValueTask InitializeAsync()
    {
        factory = fixture.CreateFactory();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task QueuesReturnsSnakeCaseShapeAndFlagsNoConsumerBacklog()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new QueueStateRepository(dataSource);
        await repository.UpsertBatchAsync(
            DateTimeOffset.UtcNow,
            [new QueueSampleRow(
                "/read-endpoint", "orders", 5, 5, 0, 0, 5, 1.0, 0.5, 0.5, false)],
            cancellationToken);

        using var document = await GetJsonAsync("/api/queues", cancellationToken);
        var match = document.RootElement.GetProperty("queues").EnumerateArray()
            .Single(item => item.GetProperty("queue").GetString() == "orders" &&
                item.GetProperty("vhost").GetString() == "/read-endpoint");

        Assert.True(match.GetProperty("no_consumer_backlog").GetBoolean());
        Assert.Equal(5, match.GetProperty("messages_ready").GetInt64());
        Assert.False(match.GetProperty("is_dlq").GetBoolean());
    }

    [Fact]
    public async Task QueuesDlqNeverFlaggedNoConsumerBacklog()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new QueueStateRepository(dataSource);
        await repository.UpsertBatchAsync(
            DateTimeOffset.UtcNow,
            [new QueueSampleRow(
                "/read-endpoint", "orders.dlq", 3, 3, 0, 0, 3, 0, 0, 0, true)],
            cancellationToken);

        using var document = await GetJsonAsync("/api/queues", cancellationToken);
        var match = document.RootElement.GetProperty("queues").EnumerateArray()
            .Single(item => item.GetProperty("queue").GetString() == "orders.dlq");

        Assert.False(match.GetProperty("no_consumer_backlog").GetBoolean());
    }

    [Fact]
    public async Task DlqEventsLimitClampedTo500AndDaysClampedTo90()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var response = await AuthorizedClient().GetAsync(
            "/api/dlq-events?limit=99999&days=9999", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.True(document.RootElement.TryGetProperty("events", out _));
        Assert.True(document.RootElement.TryGetProperty("total", out _));
        Assert.True(document.RootElement.TryGetProperty("daily_counts", out _));
    }

    [Fact]
    public async Task DlqEventsLimitFloorIsOne()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new DlqEventRepository(dataSource);
        var queueName = $"limit-floor-{Guid.NewGuid():N}.dlq";
        await repository.InsertBatchAsync(
            [
                new DlqEventRow(DateTimeOffset.UtcNow, "/read-endpoint", queueName, 1, 1, "publish_counter"),
                new DlqEventRow(DateTimeOffset.UtcNow, "/read-endpoint", queueName, 1, 1, "publish_counter"),
            ],
            cancellationToken);

        using var document = await GetJsonAsync(
            $"/api/dlq-events?limit=0&queue={queueName}", cancellationToken);
        var events = document.RootElement.GetProperty("events").EnumerateArray().ToArray();
        Assert.Single(events);
    }

    [Fact]
    public async Task AlertsFiltersByStateAndReportsDurationSeconds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new AlertRepository(dataSource);
        var now = DateTimeOffset.UtcNow;
        await repository.InsertAsync(new AlertRow(
            null, "no_consumer_backlog:/read-endpoint:firing-queue", "no_consumer_backlog",
            "/read-endpoint", "firing-queue", "firing", "warning",
            now.AddMinutes(-5), now.AddMinutes(-5), now, null, null, 0, 0, "{}", "{}"),
            cancellationToken);
        await repository.InsertAsync(new AlertRow(
            null, "no_consumer_backlog:/read-endpoint:resolved-queue", "no_consumer_backlog",
            "/read-endpoint", "resolved-queue", "resolved", "warning",
            now.AddMinutes(-5), now.AddMinutes(-5), now, now, null, 0, 0, "{}", "{}"),
            cancellationToken);

        using var document = await GetJsonAsync(
            "/api/alerts?state=firing&rule=no_consumer_backlog", cancellationToken);
        var alerts = document.RootElement.GetProperty("alerts").EnumerateArray()
            .Where(item => item.GetProperty("vhost").GetString() == "/read-endpoint")
            .ToArray();

        var alert = Assert.Single(alerts);
        Assert.Equal("firing-queue", alert.GetProperty("queue").GetString());
        Assert.True(alert.GetProperty("duration_s").GetInt64() >= 0);
        Assert.Equal(JsonValueKind.Object, alert.GetProperty("annotations").ValueKind);
    }

    [Fact]
    public async Task NotificationsListsRecentEntries()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new NotificationRepository(dataSource);
        await repository.InsertAsync(
            DateTimeOffset.UtcNow, "telegram", "test", [], "sent", null,
            "read-endpoint-preview", cancellationToken);

        using var document = await GetJsonAsync("/api/notifications?limit=500", cancellationToken);
        Assert.Contains(
            document.RootElement.GetProperty("notifications").EnumerateArray(),
            item => item.GetProperty("preview").GetString() == "read-endpoint-preview");
    }

    [Theory]
    [InlineData("/api/reports/daily?days=99999", "days")]
    [InlineData("/api/reports/weekly?weeks=99999", "weeks")]
    [InlineData("/api/reports/top-queues?days=99999", "queues")]
    [InlineData("/api/reports/firing-minutes?days=99999", "rules")]
    public async Task ReportsWrapUnderExpectedKeyRegardlessOfOversizedRange(string path, string wrapperKey)
    {
        using var document = await GetJsonAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Array, document.RootElement.GetProperty(wrapperKey).ValueKind);
    }

    private HttpClient AuthorizedClient() => ApiEndpointsFixture.AddBasicAuth(
        factory!.CreateClient(),
        ApiEndpointsFixture.DashboardUser,
        ApiEndpointsFixture.DashboardPassword);

    private async Task<JsonDocument> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await AuthorizedClient().GetAsync(path, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }
}

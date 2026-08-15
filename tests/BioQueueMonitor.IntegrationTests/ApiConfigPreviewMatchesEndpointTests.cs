using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BioQueueMonitor.Data.Repositories;
using Npgsql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `preview_matches()` in `app/web/routes_config.py` /
/// `test_preview_matches_agrees_with_shared_queue_filter`: the preview must select/exclude the
/// same queues the SAME `QueueSelector.Select` the poller uses would, reading from the last
/// polled `queue_state` snapshot rather than RabbitMQ.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiConfigPreviewMatchesEndpointTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task PreviewMatchesAgreesWithSharedQueueSelector()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        const string vhost = "/preview-endpoint-test";
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new QueueStateRepository(dataSource);
        await repository.UpsertBatchAsync(
            DateTimeOffset.UtcNow,
            [
                new QueueSampleRow(vhost, "etc.orders", 0, 0, 0, 0, null, 0, 0, 0, false),
                new QueueSampleRow(vhost, "amq.gen-abc", 0, 0, 0, 0, null, 0, 0, 0, false),
                new QueueSampleRow(vhost, "etc.orders.dlq", 0, 0, 0, 0, null, 0, 0, 0, true),
            ],
            cancellationToken);

        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        List<string> includePatterns = ["etc.*"];
        List<string> excludePatterns = ["amq.*"];
        List<string> dlqPatterns = ["*.dlq"];
        using var response = await client.PostAsJsonAsync("/api/config/preview-matches", new
        {
            vhosts = new[] { vhost },
            auto_discover = true,
            include_patterns = includePatterns,
            exclude_patterns = excludePatterns,
            dlq_patterns = dlqPatterns,
        }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("matched").GetInt32());
        Assert.Equal(1, root.GetProperty("normal").GetInt32());
        Assert.Equal(1, root.GetProperty("dlq").GetInt32());
        Assert.Equal(1, root.GetProperty("excluded").GetInt32());
        var sample = root.GetProperty("sample").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("etc.orders", sample);
        Assert.Contains("etc.orders.dlq", sample);
        Assert.DoesNotContain("amq.gen-abc", sample);
    }

    [Fact]
    public async Task PreviewMatchesFallsBackToWildcardWhenIncludePatternsIsEmpty()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        const string vhost = "/preview-endpoint-empty-include";
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        var repository = new QueueStateRepository(dataSource);
        await repository.UpsertBatchAsync(
            DateTimeOffset.UtcNow,
            [new QueueSampleRow(vhost, "anything.here", 0, 0, 0, 0, null, 0, 0, 0, false)],
            cancellationToken);

        await using var factory = fixture.CreateFactory();
        using var client = ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

        using var response = await client.PostAsJsonAsync("/api/config/preview-matches", new
        {
            vhosts = new[] { vhost },
            include_patterns = Array.Empty<string>(),
        }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(1, document.RootElement.GetProperty("matched").GetInt32());
    }

    [Fact]
    public async Task PreviewMatchesRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/config/preview-matches", new { }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

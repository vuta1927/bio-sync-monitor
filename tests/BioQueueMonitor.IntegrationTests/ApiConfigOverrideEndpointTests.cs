using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for the override CRUD handlers in `app/web/routes_config.py` /
/// `test_override_crud_round_trip` and its validation-rejection siblings: create/list/delete
/// round trip, empty-pattern and unknown-rule/param-key rejection (422), delete-missing (404).
/// Each override row is independent (auto-increment `id`), so — unlike `app_config` — tests can
/// use distinct `queue_pattern` values and run without resetting shared state.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiConfigOverrideEndpointTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task OverrideCrudRoundTrip()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);
        var pattern = $"etc.transaction.sync.{Guid.NewGuid():N}";

        using var created = await client.PostAsJsonAsync("/api/config/overrides", new
        {
            queue_pattern = pattern,
            rule = "no_consumer_backlog",
            alerts_enabled = true,
            @params = new { for_minutes = 2 },
            note = "critical queue",
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var createdDocument = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken));
        var overrideId = createdDocument.RootElement.GetProperty("id").GetInt64();

        using var listed = await client.GetAsync("/api/config/overrides", cancellationToken);
        using var listedDocument = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(cancellationToken));
        var match = listedDocument.RootElement.GetProperty("overrides").EnumerateArray()
            .Single(item => item.GetProperty("id").GetInt64() == overrideId);
        Assert.Equal(pattern, match.GetProperty("queue_pattern").GetString());
        Assert.Equal("no_consumer_backlog", match.GetProperty("rule").GetString());
        Assert.Equal(2, match.GetProperty("params").GetProperty("for_minutes").GetInt32());
        Assert.Equal("critical queue", match.GetProperty("note").GetString());

        using var deleted = await client.DeleteAsync($"/api/config/overrides/{overrideId}", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        using var listedAfter = await client.GetAsync("/api/config/overrides", cancellationToken);
        using var listedAfterDocument = JsonDocument.Parse(
            await listedAfter.Content.ReadAsStringAsync(cancellationToken));
        Assert.DoesNotContain(
            listedAfterDocument.RootElement.GetProperty("overrides").EnumerateArray(),
            item => item.GetProperty("id").GetInt64() == overrideId);
    }

    [Fact]
    public async Task OverrideCreateWithoutAlertsEnabledFieldDefaultsToTrue()
    {
        // Mirrors Pydantic's `alerts_enabled: bool = True` default in
        // `app/web/config_schemas.py` — omitting the field entirely (not sending `false`) must
        // still create an enabled override, not a silently-disabled one.
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);
        var pattern = $"etc.default-enabled.{Guid.NewGuid():N}";

        using var created = await client.PostAsJsonAsync(
            "/api/config/overrides", new { queue_pattern = pattern, @params = new { } },
            TestContext.Current.CancellationToken);
        var overrideId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .RootElement.GetProperty("id").GetInt64();

        using var listed = await client.GetAsync("/api/config/overrides", TestContext.Current.CancellationToken);
        var match = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .RootElement.GetProperty("overrides").EnumerateArray()
            .Single(item => item.GetProperty("id").GetInt64() == overrideId);
        Assert.True(match.GetProperty("alerts_enabled").GetBoolean());
    }

    [Fact]
    public async Task OverridePutUpdatesExistingRow()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);
        var pattern = $"etc.updateable.{Guid.NewGuid():N}";

        using var created = await client.PostAsJsonAsync(
            "/api/config/overrides", new { queue_pattern = pattern, @params = new { } }, cancellationToken);
        var overrideId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken))
            .RootElement.GetProperty("id").GetInt64();

        using var updated = await client.PutAsJsonAsync(
            $"/api/config/overrides/{overrideId}",
            new { queue_pattern = pattern, note = "updated note", @params = new { } },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        using var listed = await client.GetAsync("/api/config/overrides", cancellationToken);
        var match = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(cancellationToken))
            .RootElement.GetProperty("overrides").EnumerateArray()
            .Single(item => item.GetProperty("id").GetInt64() == overrideId);
        Assert.Equal("updated note", match.GetProperty("note").GetString());
    }

    [Fact]
    public async Task OverrideEmptyQueuePatternRejectedWith422()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/config/overrides",
            new { queue_pattern = "   ", @params = new { } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task OverrideUnknownRuleRejectedWith422()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/config/overrides",
            new { queue_pattern = "orders", rule = "not-a-real-rule", @params = new { } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task OverrideUnknownParamKeyRejectedWith422()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/config/overrides",
            new { queue_pattern = "orders", @params = new { totally_unknown_key = 1 } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task OverrideDeleteMissingReturns404()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);

        using var response = await client.DeleteAsync(
            "/api/config/overrides/999999999", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task OverridesRequireAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/config/overrides", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// Parity for `tests/e2e/test_runtime_config_change_flow.py::test_override_repo_disables_alerts`
    /// — proves `alerts_enabled: false` round-trips through the repository (not just the `true`
    /// default already exercised by <see cref="OverrideCrudRoundTrip"/> and
    /// <see cref="OverrideCreateWithoutAlertsEnabledFieldDefaultsToTrue"/>).
    /// </summary>
    [Fact]
    public async Task OverrideCreateWithAlertsEnabledFalsePersists()
    {
        await using var factory = fixture.CreateFactory();
        using var client = AuthorizedClient(factory);
        var pattern = $"etc.disabled.{Guid.NewGuid():N}";

        using var created = await client.PostAsJsonAsync(
            "/api/config/overrides",
            new { queue_pattern = pattern, alerts_enabled = false, @params = new { } },
            TestContext.Current.CancellationToken);
        var overrideId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .RootElement.GetProperty("id").GetInt64();

        using var listed = await client.GetAsync("/api/config/overrides", TestContext.Current.CancellationToken);
        var match = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .RootElement.GetProperty("overrides").EnumerateArray()
            .Single(item => item.GetProperty("id").GetInt64() == overrideId);
        Assert.False(match.GetProperty("alerts_enabled").GetBoolean());
    }

    /// <summary>
    /// Parity for `tests/test_config_endpoints.py::test_delete_override_logs_actor` — proves the
    /// acting operator and override id both land in the audit log line (`LogOverrideDeleted` in
    /// `ConfigOverrideEndpoints.cs`).
    /// </summary>
    [Fact]
    public async Task DeleteOverrideLogsTriggeringActorAndOverrideId()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var capture = new TestLogCapture();
        await using var factory = fixture.CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(capture)));
        using var client = AuthorizedClient(factory);
        var pattern = $"etc.delete-logged.{Guid.NewGuid():N}";

        using var created = await client.PostAsJsonAsync(
            "/api/config/overrides", new { queue_pattern = pattern, @params = new { } }, cancellationToken);
        var overrideId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken))
            .RootElement.GetProperty("id").GetInt64();

        using var deleted = await client.DeleteAsync($"/api/config/overrides/{overrideId}", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Contains(capture.Messages, message =>
            message.Contains(ApiEndpointsFixture.DashboardUser, StringComparison.Ordinal) &&
            message.Contains(overrideId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    private static HttpClient AuthorizedClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory) =>
        ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);
}

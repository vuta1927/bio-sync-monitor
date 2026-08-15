using System.Net;
using System.Text;
using System.Text.Json;
using BioQueueMonitor.Configuration;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// HTTP-level parity for `get_config()`/`put_config()` in `app/web/routes_config.py` /
/// `tests/test_config_endpoints.py` and `tests/test_config_secret_leak.py`: snake_case shape,
/// version bump on save, stale-version 409, invalid-value 422 with field errors, and — the most
/// security-sensitive part of this phase — no secret value ever appears in the response body.
///
/// `app_config` is a single global row (id=1, enforced by CHECK) shared by the whole test
/// collection, and `MigrationStartupService` (which would normally seed/reload it) is skipped in
/// the `Testing` environment (see `DataRegistrationExtensions`), so each fresh
/// `WebApplicationFactory`'s `ConfigService` cache always starts at version 0 regardless of what
/// is in the DB. Tests that need a successful PUT reset the row to version 0 first so the fresh
/// app's cached `expectedVersion` matches.
/// </summary>
[Collection(nameof(ApiEndpointsTestGroup))]
public sealed class ApiConfigCoreEndpointTests(ApiEndpointsFixture fixture)
{
    [Fact]
    public async Task GetConfigReturnsSnakeCaseShapeAndSecretsStatus()
    {
        await using var factory = fixture.CreateFactory();
        using var response = await AuthorizedClient(factory).GetAsync(
            "/api/config", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        Assert.True(root.TryGetProperty("data", out var data));
        Assert.True(data.TryGetProperty("poll_interval_seconds", out _));
        Assert.True(root.TryGetProperty("version", out _));
        Assert.True(root.TryGetProperty("source", out _));
        Assert.True(root.TryGetProperty("updated_by", out _));
        Assert.True(root.TryGetProperty("secrets_status", out var secretsStatus));
        Assert.True(secretsStatus.TryGetProperty("rabbitmq_password", out _));
        Assert.True(secretsStatus.TryGetProperty("telegram_bot_token", out _));
        Assert.True(secretsStatus.TryGetProperty("smtp_password", out _));
    }

    [Fact]
    public async Task GetConfigRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/config", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PutConfigBumpsVersionAndReportsActorAsUpdatedBy()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ResetConfigRowAsync(0, cancellationToken);
        await using var factory = fixture.CreateFactory();

        using var response = await AuthorizedClient(factory).PutAsync(
            "/api/config",
            JsonContent("""{"data":{"poll_interval_seconds":45},"version":0}"""),
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal(45, root.GetProperty("data").GetProperty("poll_interval_seconds").GetInt32());
        Assert.Equal(ApiEndpointsFixture.DashboardUser, root.GetProperty("updated_by").GetString());
    }

    [Fact]
    public async Task PutConfigStaleVersionReturns409AndLeavesRowUnchanged()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ResetConfigRowAsync(0, cancellationToken);
        await using var factory = fixture.CreateFactory();

        using var response = await AuthorizedClient(factory).PutAsync(
            "/api/config",
            JsonContent("""{"data":{"poll_interval_seconds":45},"version":999}"""),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await ReadRowVersionAsync(cancellationToken));
    }

    [Fact]
    public async Task PutConfigInvalidValueReturns422WithFieldErrors()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ResetConfigRowAsync(0, cancellationToken);
        await using var factory = fixture.CreateFactory();

        using var response = await AuthorizedClient(factory).PutAsync(
            "/api/config",
            JsonContent("""{"data":{"poll_interval_seconds":1},"version":0}"""),
            cancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var fields = document.RootElement.GetProperty("detail").EnumerateArray()
            .Select(item => item.GetProperty("field").GetString())
            .ToArray();
        Assert.Contains("poll_interval_seconds", fields);
        Assert.Equal(0, await ReadRowVersionAsync(cancellationToken));
    }

    [Fact]
    public async Task PostingSecretNamedKeyIsSilentlyDroppedAndNeverAppearsInResponse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ResetConfigRowAsync(0, cancellationToken);
        await using var factory = fixture.CreateFactory();

        using var response = await AuthorizedClient(factory).PutAsync(
            "/api/config",
            JsonContent("""{"data":{"telegram_bot_token":"LEAKED-VALUE","poll_interval_seconds":45},"version":0}"""),
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.DoesNotContain("LEAKED-VALUE", body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(45, data.GetProperty("poll_interval_seconds").GetInt32());
        // "telegram_bot_token" legitimately appears as a `secrets_status` dictionary key
        // elsewhere in the body — the leak-relevant assertion is that it was NOT merged into
        // `data` (RuntimeConfig has no such property, so the merge silently drops it).
        Assert.False(data.TryGetProperty("telegram_bot_token", out _));
    }

    [Fact]
    public async Task GetConfigNeverContainsConfiguredSecretValuesAndOmitsDashboardPassword()
    {
        const string distinctiveRabbitPassword = "super-secret-rmq-pw-config-core";
        const string distinctiveTelegramToken = "super-secret-bot-token-config-core";
        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            ["RABBITMQ_PASSWORD"] = distinctiveRabbitPassword,
            ["TELEGRAM_BOT_TOKEN"] = distinctiveTelegramToken,
        });

        using var response = await AuthorizedClient(factory).GetAsync(
            "/api/config", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(distinctiveRabbitPassword, body, StringComparison.Ordinal);
        Assert.DoesNotContain(distinctiveTelegramToken, body, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiEndpointsFixture.DashboardPassword, body, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(body);
        var secretsStatus = document.RootElement.GetProperty("secrets_status");
        Assert.False(secretsStatus.TryGetProperty("dashboard_password", out _));
        var telegramStatus = secretsStatus.GetProperty("telegram_bot_token");
        Assert.True(telegramStatus.GetProperty("configured").GetBoolean());
        Assert.NotEqual(string.Empty, telegramStatus.GetProperty("hint").GetString());
    }

    /// <summary>
    /// Parity for `tests/security/test_no_secret_leakage.py::test_smtp_password_never_in_config_response`
    /// and `test_smtp_password_hint_shown_not_value` — SMTP wasn't covered by the rabbit/telegram
    /// markers already asserted in <see cref="GetConfigNeverContainsConfiguredSecretValuesAndOmitsDashboardPassword"/>.
    /// </summary>
    [Fact]
    public async Task GetConfigNeverContainsSmtpPasswordValueAndHintIsMaskedNotValue()
    {
        const string distinctiveSmtpPassword = "super-secret-smtp-pw-config-core";
        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            ["SMTP_PASSWORD"] = distinctiveSmtpPassword,
        });

        using var response = await AuthorizedClient(factory).GetAsync(
            "/api/config", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(distinctiveSmtpPassword, body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var smtpStatus = document.RootElement.GetProperty("secrets_status").GetProperty("smtp_password");
        Assert.True(smtpStatus.GetProperty("configured").GetBoolean());
        Assert.NotEqual(string.Empty, smtpStatus.GetProperty("hint").GetString());
        Assert.DoesNotContain(distinctiveSmtpPassword, smtpStatus.GetProperty("hint").GetString()!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Parity for `tests/security/test_no_secret_leakage.py::test_posting_smtp_password_is_silently_dropped`
    /// — the same silent-drop mechanism as <see cref="PostingSecretNamedKeyIsSilentlyDroppedAndNeverAppearsInResponse"/>
    /// (there is no `smtp_password` property on `RuntimeConfig`, so the merge structurally cannot
    /// persist it), asserted here for the SMTP field name specifically since that's a distinct
    /// security-relevant scenario in the source test suite.
    /// </summary>
    [Fact]
    public async Task PostingSmtpPasswordIsSilentlyDroppedAndNeverAppearsInResponse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ResetConfigRowAsync(0, cancellationToken);
        await using var factory = fixture.CreateFactory();

        using var response = await AuthorizedClient(factory).PutAsync(
            "/api/config",
            JsonContent("""{"data":{"smtp_password":"LEAKED-VALUE","poll_interval_seconds":50},"version":0}"""),
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.DoesNotContain("LEAKED-VALUE", body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(50, data.GetProperty("poll_interval_seconds").GetInt32());
        Assert.False(data.TryGetProperty("smtp_password", out _));
    }

    /// <summary>
    /// Parity for `tests/test_config_secret_leak.py::test_env_secret_still_applies_after_drop`
    /// and `tests/security/test_no_secret_leakage.py::test_env_smtp_password_still_applies_after_drop`
    /// — a PUT attempting to set a secret-named key is silently dropped, so the env-sourced
    /// <see cref="SettingsOptions"/> value (never touched by config writes, which only mutate the
    /// DB-backed `RuntimeConfig` overlay) must remain exactly what it was before the request.
    /// </summary>
    [Theory]
    [InlineData("TELEGRAM_BOT_TOKEN", "telegram_bot_token", "super-secret-bot-token-env-drop")]
    [InlineData("SMTP_PASSWORD", "smtp_password", "super-secret-smtp-pw-env-drop")]
    public async Task EnvSourcedSecretStillAppliesAfterPutAttemptsToDropIt(
        string envVariable, string configKey, string distinctiveValue)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ResetConfigRowAsync(0, cancellationToken);
        await using var factory = fixture.CreateFactory(new Dictionary<string, string?>
        {
            [envVariable] = distinctiveValue,
        });

        using var response = await AuthorizedClient(factory).PutAsync(
            "/api/config",
            JsonContent($$"""{"data":{"{{configKey}}":"LEAKED-VALUE"},"version":0}"""),
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var settings = factory.Services.GetRequiredService<IOptions<SettingsOptions>>().Value;
        var actual = envVariable == "TELEGRAM_BOT_TOKEN" ? settings.TelegramBotToken : settings.SmtpPassword;
        Assert.Equal(distinctiveValue, actual);
    }

    /// <summary>Parity for `tests/security/test_no_secret_leakage.py::test_unauthenticated_config_write_rejected`.</summary>
    [Fact]
    public async Task PutConfigRequiresAuth()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.PutAsync(
            "/api/config",
            JsonContent("""{"data":{"poll_interval_seconds":50},"version":1}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static HttpClient AuthorizedClient(WebApplicationFactory<Program> factory) =>
        ApiEndpointsFixture.AddBasicAuth(
            factory.CreateClient(), ApiEndpointsFixture.DashboardUser, ApiEndpointsFixture.DashboardPassword);

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    private async Task ResetConfigRowAsync(int version, CancellationToken cancellationToken)
    {
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM app_config", cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app_config (id, data, version, updated_by) " +
            "VALUES (1, '{}'::jsonb, @version, 'seed')",
            new { version },
            cancellationToken: cancellationToken));
    }

    private async Task<int> ReadRowVersionAsync(CancellationToken cancellationToken)
    {
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleAsync<int>(new CommandDefinition(
            "SELECT version FROM app_config WHERE id = 1", cancellationToken: cancellationToken));
    }
}

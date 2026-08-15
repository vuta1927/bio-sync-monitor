using System.Text.Json.Serialization;
using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Web.Auth;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// POST /api/config/test-connection and /test-message — ported from `test_connection()` /
/// `test_message()` in `app/web/routes_config.py`. Both cooldown (429) and log the acting
/// operator. `test-connection` reaches the already-configured RabbitMQ management client (the
/// Python source has no request body either — it tests the CURRENT saved connection, not an
/// unsaved one being typed). `test-message` builds the same channel shapes
/// `AlertsRegistrationExtensions.BuildChannels` uses but with an UNSAVED `target_override`, so
/// operators can validate a chat id/recipient before saving it.
/// </summary>
internal static partial class ConfigTestEndpoints
{
    private static readonly HashSet<string> KnownChannels = new(StringComparer.Ordinal) { "telegram", "smtp" };

    public static RouteGroupBuilder MapConfigTestEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/test-connection", PostTestConnectionAsync);
        group.MapPost("/test-message", PostTestMessageAsync);
        return group;
    }

    private static async Task<IResult> PostTestConnectionAsync(
        IRabbitMqManagementClient managementClient,
        TestConnectionCooldownTracker cooldown,
        TimeProvider timeProvider,
        HttpContext httpContext,
        ILogger<ConfigTestEndpointsLogCategory> logger,
        CancellationToken cancellationToken)
    {
        if (!cooldown.TryEnter())
        {
            return TypedResults.Json(
                new DetailBody("test connection is cooling down"), statusCode: StatusCodes.Status429TooManyRequests);
        }

        LogTestConnectionTriggered(logger, httpContext.GetActor());
        var start = timeProvider.GetTimestamp();
        try
        {
            var overview = await managementClient.GetOverviewAsync(cancellationToken);
            return TypedResults.Json(new TestConnectionOkResponse(
                true, ElapsedMs(timeProvider, start), overview.RabbitMqVersion, overview.ClusterName));
        }
        catch (ManagementApiException exception)
        {
            // exception.Message is built from status code + a body snippet, never the
            // management URL/credentials used to reach it — safe to surface verbatim.
            return TypedResults.Json(new TestConnectionFailResponse(false, ElapsedMs(timeProvider, start), exception.Message));
        }
    }

    private static async Task<IResult> PostTestMessageAsync(
        TestMessageRequest body,
        IConfigSnapshotProvider configProvider,
        IOptions<SettingsOptions> settingsOptions,
        TelegramBotApiClient telegramClient,
        ISmtpTransport smtpTransport,
        RateLimiter telegramRateLimiter,
        TestSender testSender,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!KnownChannels.Contains(body.Channel))
        {
            return TypedResults.Json(
                new DetailBody($"unknown channel: {body.Channel}"), statusCode: StatusCodes.Status404NotFound);
        }

        var settings = settingsOptions.Value;
        var runtime = configProvider.Get().Runtime;
        IAlertChannel channel = body.Channel == "telegram"
            ? new TelegramChannel(settings.TelegramBotToken, runtime.TelegramChatId, telegramClient)
            : new SmtpChannel(
                runtime.SmtpHost,
                runtime.SmtpPort,
                settings.SmtpUser,
                settings.SmtpPassword,
                runtime.SmtpFrom,
                runtime.SmtpRecipients,
                settings.SmtpStartTls,
                smtpTransport);
        var rateLimiter = body.Channel == "telegram" ? telegramRateLimiter : null;

        try
        {
            var result = await testSender.SendTestAsync(
                body.Channel, channel, body.TargetOverride, rateLimiter, httpContext.GetActor(), cancellationToken);
            return TypedResults.Json(new TestSendResponse(result.Ok, result.LatencyMs, result.Error));
        }
        catch (TestSendCooldownException exception)
        {
            return TypedResults.Json(new DetailBody(exception.Message), statusCode: StatusCodes.Status429TooManyRequests);
        }
    }

    private static int ElapsedMs(TimeProvider timeProvider, long start) =>
        (int)timeProvider.GetElapsedTime(start).TotalMilliseconds;

    [LoggerMessage(0, LogLevel.Information, "test-connection triggered by {Actor}")]
    private static partial void LogTestConnectionTriggered(ILogger logger, string actor);
}

/// <summary>Non-static marker used purely to name the `ILogger&lt;T&gt;` category for
/// test-connection audit logs.</summary>
internal sealed class ConfigTestEndpointsLogCategory;

/// <summary>
/// Global (not per-channel) 10s cooldown, matching `TEST_CONNECTION_COOLDOWN_S` in
/// `app/web/routes_config.py`. A dedicated singleton (registered by
/// <see cref="ConfigApiRegistrationExtensions"/>) rather than reusing <see cref="TestSender"/>'s
/// per-channel cooldown, since this guards a RabbitMQ management call, not a channel send.
/// </summary>
internal sealed class TestConnectionCooldownTracker(TimeProvider timeProvider)
{
    private const int CooldownSeconds = 10;
    private readonly Lock gate = new();
    private long? lastAttempt;

    public bool TryEnter()
    {
        lock (gate)
        {
            var now = timeProvider.GetTimestamp();
            if (lastAttempt is { } last && timeProvider.GetElapsedTime(last, now).TotalSeconds < CooldownSeconds)
            {
                return false;
            }

            lastAttempt = now;
            return true;
        }
    }
}

internal sealed record TestMessageRequest(
    [property: JsonPropertyName("channel")] string Channel = "telegram",
    [property: JsonPropertyName("target_override")] string? TargetOverride = null);

internal sealed record TestConnectionOkResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("latency_ms")] int LatencyMs,
    [property: JsonPropertyName("rabbitmq_version")] string RabbitmqVersion,
    [property: JsonPropertyName("cluster_name")] string ClusterName);

internal sealed record TestConnectionFailResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("latency_ms")] int LatencyMs,
    [property: JsonPropertyName("error")] string Error);

internal sealed record TestSendResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("latency_ms")] int LatencyMs,
    [property: JsonPropertyName("error")] string? Error);

using System.Text.Json.Serialization;
using BioQueueMonitor.Polling;
using BioQueueMonitor.Web.Auth;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// POST /api/poll-now — ported from `api_poll_now()` in `app/web/routes_api.py`. Returns 409
/// when `PollCoordinator.TriggerManualAsync` reports a cycle is already in flight (scheduled
/// poll holding the local gate, or another operator's manual trigger).
/// </summary>
internal static partial class PollEndpoints
{
    public static RouteGroupBuilder MapPollEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/poll-now", PostPollNowAsync);
        return group;
    }

    private static async Task<IResult> PostPollNowAsync(
        PollCoordinator coordinator,
        HttpContext httpContext,
        ILogger<PollNowLogCategory> logger,
        CancellationToken cancellationToken)
    {
        LogManualPollTriggered(logger, httpContext.GetActor());

        var outcome = await coordinator.TriggerManualAsync(cancellationToken);
        if (outcome is null)
        {
            return TypedResults.Json(
                new PollNowConflictBody("a poll is already in flight"),
                statusCode: StatusCodes.Status409Conflict);
        }

        return TypedResults.Json(new PollNowResponse(
            outcome.Poll.Ok, outcome.Poll.Samples.Count, outcome.Poll.Error));
    }

    [LoggerMessage(0, LogLevel.Information, "manual poll triggered by {Actor}")]
    private static partial void LogManualPollTriggered(ILogger logger, string actor);
}

/// <summary>Non-static marker used purely to name the `ILogger&lt;T&gt;` category for poll-now audit logs.</summary>
internal sealed class PollNowLogCategory;

internal sealed record PollNowResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("queue_count")] int QueueCount,
    [property: JsonPropertyName("error")] string? Error);

internal sealed record PollNowConflictBody([property: JsonPropertyName("detail")] string Detail);

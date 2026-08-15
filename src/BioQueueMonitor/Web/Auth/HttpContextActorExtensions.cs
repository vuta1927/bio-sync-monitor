namespace BioQueueMonitor.Web.Auth;

/// <summary>
/// Reads the authenticated dashboard username stashed by <see cref="BasicAuthEndpointFilter"/>
/// so downstream endpoint handlers can log it as the audit "actor" without re-parsing headers.
/// </summary>
internal static class HttpContextActorExtensions
{
    internal const string ActorItemKey = "bio-queue-monitor.actor";

    public static string GetActor(this HttpContext httpContext) =>
        httpContext.Items.TryGetValue(ActorItemKey, out var actor) && actor is string username
            ? username
            : "unknown";
}

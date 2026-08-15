using BioQueueMonitor.Web.Auth;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// Wires the `/api` route group behind <see cref="BasicAuthEndpointFilter"/> — applied once at
/// the group level (not per-route) so no endpoint can be added later without auth, mirroring
/// the router-level dependency in `app/web/routes_api.py`.
/// </summary>
internal static class ApiEndpointsRegistrationExtensions
{
    public static IEndpointRouteBuilder MapMonitorApi(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api").AddEndpointFilter<BasicAuthEndpointFilter>();
        group
            .MapQueueEndpoints()
            .MapDlqEventEndpoints()
            .MapAlertEndpoints()
            .MapNotificationEndpoints()
            .MapReportEndpoints()
            .MapPollEndpoints();
        return endpoints;
    }
}

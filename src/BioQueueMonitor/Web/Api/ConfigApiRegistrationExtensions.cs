using BioQueueMonitor.Web.Auth;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// Wires the `/api/config` route group behind <see cref="BasicAuthEndpointFilter"/>, mirroring
/// `ApiEndpointsRegistrationExtensions.MapMonitorApi` for the sibling `/api` group. Kept as its
/// own group/extension (mapped separately from `Program.cs`) so the config-write endpoints stay
/// isolated from the read-only API surface owned by another chunk of this phase — no shared file
/// needs editing to add this route group. Also registers the one config-API-only service
/// (<see cref="TestConnectionCooldownTracker"/>) that has no natural home in
/// Alerts/RabbitMq/Data's own registration extensions.
/// </summary>
internal static class ConfigApiRegistrationExtensions
{
    public static IServiceCollection AddConfigApi(this IServiceCollection services)
    {
        services.AddSingleton<TestConnectionCooldownTracker>();
        return services;
    }

    public static IEndpointRouteBuilder MapConfigApi(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/config").AddEndpointFilter<BasicAuthEndpointFilter>();
        group
            .MapConfigEndpoints()
            .MapConfigPreviewEndpoints()
            .MapConfigTestEndpoints()
            .MapConfigOverrideEndpoints();
        return endpoints;
    }
}

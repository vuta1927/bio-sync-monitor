using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using BioQueueMonitor.Configuration;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Auth;

/// <summary>
/// Router-level HTTP Basic auth, ported from `app/web/auth.py`. Applied once to the `/api`
/// route group (and, in a follow-up chunk, the page routes) so no individual endpoint can be
/// forgotten. `/healthz` is mapped outside any group carrying this filter and stays public.
/// </summary>
internal sealed class BasicAuthEndpointFilter(IOptions<SettingsOptions> settingsOptions) : IEndpointFilter
{
    private static readonly JsonHttpResult<UnauthorizedBody> UnauthorizedResult = TypedResults.Json(
        new UnauthorizedBody("Unauthorized"),
        statusCode: StatusCodes.Status401Unauthorized);

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var settings = settingsOptions.Value;
        if (!settings.DashboardAuthEnabled)
        {
            context.HttpContext.Items[HttpContextActorExtensions.ActorItemKey] = "auth-disabled";
            return await next(context);
        }

        var header = context.HttpContext.Request.Headers.Authorization.ToString();
        if (!BasicAuthHeaderParser.TryParse(header, out var username, out var password) ||
            !IsAuthorized(settings, username, password))
        {
            context.HttpContext.Response.Headers.WWWAuthenticate = "Basic realm=\"bio-queue-monitor\"";
            return UnauthorizedResult;
        }

        context.HttpContext.Items[HttpContextActorExtensions.ActorItemKey] = username;
        return await next(context);
    }

    private static bool IsAuthorized(SettingsOptions settings, string username, string password) =>
        FixedTimeEquals(settings.DashboardUser, username) &
        FixedTimeEquals(settings.DashboardPassword, password);

    /// <summary>
    /// Constant-time string compare mirroring Python's `secrets.compare_digest`: unequal
    /// lengths still run a same-cost comparison before reporting failure, avoiding an early
    /// return that would leak the expected length via timing. Uses `&amp;` (not `&amp;&amp;`) at the
    /// call site so both username and password checks always execute regardless of order.
    /// </summary>
    private static bool FixedTimeEquals(string expected, string actual)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        if (expectedBytes.Length != actualBytes.Length)
        {
            CryptographicOperations.FixedTimeEquals(expectedBytes, expectedBytes);
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private sealed record UnauthorizedBody([property: JsonPropertyName("detail")] string Detail);
}

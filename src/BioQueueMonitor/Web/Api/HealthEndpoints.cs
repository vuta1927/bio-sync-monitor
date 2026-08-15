using System.Text.Json.Serialization;
using Npgsql;

namespace BioQueueMonitor.Web.Api;

/// <summary>
/// GET /healthz — ported from the `healthz()` closure in `app/main.py`. Always public (mapped
/// outside every auth-carrying group, matching the Python route living on its own router with no
/// `require_auth` dependency) and must never 500, even before the DB pool is ready — a container
/// healthcheck hitting this during startup should see 200/"degraded", not a crash.
/// </summary>
internal static class HealthEndpoints
{
    private static readonly TimeSpan DbCheckTimeout = TimeSpan.FromSeconds(2);

    public static IEndpointRouteBuilder MapHealthzEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/healthz", GetHealthzAsync);
        return endpoints;
    }

    private static async Task<IResult> GetHealthzAsync(
        NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        bool databaseOk;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(DbCheckTimeout);
            await using var connection = await dataSource.OpenConnectionAsync(cts.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(cts.Token);
            databaseOk = true;
        }
        catch (Exception)
        {
            databaseOk = false;
        }

        var status = databaseOk ? "ok" : "degraded";
        return TypedResults.Json(new HealthzResponse(status, databaseOk ? "ok" : "error"));
    }
}

internal sealed record HealthzResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("database")] string Database);

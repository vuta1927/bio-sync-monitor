namespace BioQueueMonitor.Web.Api;

/// <summary>
/// Server-side clamping for list/report query parameters. Ported from `_clamp()` in
/// `app/web/routes_api.py` — a client asking for `limit=99999` gets 500, not a full-table dump.
/// </summary>
internal static class QueryClamp
{
    public static int Clamp(int value, int minimum, int maximum) =>
        Math.Max(minimum, Math.Min(maximum, value));
}

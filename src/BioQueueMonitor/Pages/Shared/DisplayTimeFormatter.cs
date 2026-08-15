using System.Globalization;

namespace BioQueueMonitor.Web.Pages;

/// <summary>
/// Formats timestamps for the dashboard pages, mirroring the `fmt_dt` Jinja filter in
/// `app/web/routes_pages.py`. <see cref="Format"/> converts a UTC instant into the operator's
/// display timezone; <see cref="FormatLocal"/> renders a value that a SQL query already
/// localized (e.g. `ReportRepository`'s `date_trunc(... AT TIME ZONE @timezone)` buckets)
/// without converting it a second time.
/// </summary>
internal static class DisplayTimeFormatter
{
    private const string NullPlaceholder = "—";
    private const string Pattern = "yyyy-MM-dd HH:mm:ss";

    public static string Format(DateTimeOffset? value, string timeZoneId)
    {
        if (value is null)
        {
            return NullPlaceholder;
        }

        var zone = ResolveZone(timeZoneId);
        var local = TimeZoneInfo.ConvertTime(value.Value, zone);
        return local.ToString(Pattern, CultureInfo.InvariantCulture);
    }

    public static string FormatLocal(DateTime value) => value.ToString(Pattern, CultureInfo.InvariantCulture);

    private static TimeZoneInfo ResolveZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}

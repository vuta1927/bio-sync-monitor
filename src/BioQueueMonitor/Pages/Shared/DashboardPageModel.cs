using BioQueueMonitor.Configuration;
using BioQueueMonitor.Polling;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>
/// Shared nav/connection-status context for all six dashboard pages, ported from `_nav_ctx()`
/// in `app/web/routes_pages.py`. Concrete pages set <see cref="Active"/>/<see cref="Title"/>;
/// `Shared/_Layout.cshtml` reads the rest of this base type to render the sidebar.
/// </summary>
internal abstract class DashboardPageModel(
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator,
    ConfigService configService) : PageModel
{
    public abstract string Active { get; }

    public abstract string Title { get; }

    public string MgmtUrl => settingsOptions.Value.RabbitMqManagementUrl;

    public bool? LastPollOk => pollCoordinator.LastResult?.Ok;

    public int PollIntervalSeconds => configService.Get().Runtime.PollIntervalSeconds;

    public string DisplayTimezone => settingsOptions.Value.DisplayTimezone;

    /// <summary>Exposed so subclasses can read settings/config without also capturing the
    /// primary-constructor parameter themselves (which trips CS9107 under
    /// `TreatWarningsAsErrors` when the same parameter is both forwarded to this base
    /// constructor and used in the derived class body).</summary>
    protected SettingsOptions Settings => settingsOptions.Value;

    protected ConfigService ConfigSnapshot => configService;

    public string FormattedLastPollAt => DisplayTimeFormatter.Format(pollCoordinator.LastResult?.Timestamp, DisplayTimezone);

    protected string FormatInstant(DateTimeOffset? value) => DisplayTimeFormatter.Format(value, DisplayTimezone);

    protected string FormatInstant(DateTimeOffset value) => DisplayTimeFormatter.Format(value, DisplayTimezone);
}

using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>Alerts screen ("/alerts") — ported from `page_alerts()` in `app/web/routes_pages.py`.</summary>
internal sealed class AlertsModel(
    AlertRepository alertRepository,
    NotificationRepository notificationRepository,
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator,
    ConfigService configService) : DashboardPageModel(settingsOptions, pollCoordinator, configService)
{
    public override string Active => "alerts";

    public override string Title => "Cảnh báo · bio-queue-monitor";

    public IReadOnlyList<AlertRow> Alerts { get; private set; } = [];

    public IReadOnlyList<NotificationRow> Notifications { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Alerts = await alertRepository.ListFilteredAsync(null, null, 100, 0, cancellationToken);
        Notifications = await notificationRepository.ListRecentAsync(50, cancellationToken);
    }

    public string FormatTs(DateTimeOffset value) => FormatInstant(value);
}

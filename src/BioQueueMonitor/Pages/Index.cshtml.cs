using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>Overview screen ("/") — ported from `page_overview()` in `app/web/routes_pages.py`.</summary>
internal sealed class IndexModel(
    QueueStateRepository queueStateRepository,
    AlertRepository alertRepository,
    DlqEventRepository dlqEventRepository,
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator,
    ConfigService configService) : DashboardPageModel(settingsOptions, pollCoordinator, configService)
{
    public override string Active => "overview";

    public override string Title => "Tổng quan · bio-queue-monitor";

    public IReadOnlyList<CurrentQueueRow> Queues { get; private set; } = [];

    public IReadOnlyList<CurrentQueueRow> StuckQueues { get; private set; } = [];

    public long ActiveAlerts { get; private set; }

    public long PendingAlerts { get; private set; }

    public long DlqToday { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Queues = await queueStateRepository.ListCurrentAsync(cancellationToken);
        StuckQueues = [.. Queues.Where(q => !q.IsDlq && q.Consumers == 0 && q.MessagesReady > 0)];
        ActiveAlerts = await alertRepository.CountFilteredAsync("firing", null, cancellationToken);
        PendingAlerts = await alertRepository.CountFilteredAsync("pending", null, cancellationToken);
        DlqToday = await dlqEventRepository.CountFilteredAsync(null, 1, cancellationToken);
    }
}

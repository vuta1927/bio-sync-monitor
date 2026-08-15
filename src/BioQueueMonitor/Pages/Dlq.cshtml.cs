using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>DLQ events screen ("/dlq") — ported from `page_dlq()` in `app/web/routes_pages.py`.</summary>
internal sealed class DlqModel(
    DlqEventRepository dlqEventRepository,
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator,
    ConfigService configService) : DashboardPageModel(settingsOptions, pollCoordinator, configService)
{
    public override string Active => "dlq";

    public override string Title => "DLQ Events · bio-queue-monitor";

    public IReadOnlyList<DlqEventRow> Events { get; private set; } = [];

    public IReadOnlyList<DlqDailyCountRow> DailyCounts { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Events = await dlqEventRepository.ListFilteredAsync(null, 14, 100, 0, cancellationToken);
        DailyCounts = await dlqEventRepository.DailyCountsAsync(14, cancellationToken);
    }

    public string FormatTs(DateTimeOffset value) => FormatInstant(value);
}

using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>
/// Reports screen ("/reports") — ported from `page_reports()` in `app/web/routes_pages.py`.
/// Day/week bucketing happens in SQL against the display timezone (see
/// <see cref="ReportRepository.DailySummaryAsync"/>), so <see cref="PeriodSummaryRow.Period"/>
/// is already wall-clock-local and is rendered as-is, not converted a second time.
/// </summary>
internal sealed class ReportsModel(
    ReportRepository reportRepository,
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator,
    ConfigService configService) : DashboardPageModel(settingsOptions, pollCoordinator, configService)
{
    public override string Active => "reports";

    public override string Title => "Báo cáo · bio-queue-monitor";

    public IReadOnlyList<PeriodSummaryRow> Daily { get; private set; } = [];

    public IReadOnlyList<PeriodSummaryRow> Weekly { get; private set; } = [];

    public IReadOnlyList<TopQueueRow> TopQueues { get; private set; } = [];

    public IReadOnlyList<AlertFiringMinutesRow> FiringMinutes { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var timezone = DisplayTimezone;
        Daily = await reportRepository.DailySummaryAsync(30, timezone, cancellationToken);
        Weekly = await reportRepository.WeeklySummaryAsync(12, timezone, cancellationToken);
        TopQueues = await reportRepository.TopQueuesAsync(30, cancellationToken: cancellationToken);
        FiringMinutes = await reportRepository.AlertFiringMinutesAsync(30, cancellationToken);
    }

    public static string FormatPeriod(DateTime value) => DisplayTimeFormatter.FormatLocal(value);
}

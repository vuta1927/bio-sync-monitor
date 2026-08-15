using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>Queues screen ("/queues") — ported from `page_queues()` in `app/web/routes_pages.py`.</summary>
internal sealed class QueuesModel(
    QueueStateRepository queueStateRepository,
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator,
    ConfigService configService) : DashboardPageModel(settingsOptions, pollCoordinator, configService)
{
    public override string Active => "queues";

    public override string Title => "Queues · bio-queue-monitor";

    public IReadOnlyList<CurrentQueueRow> Queues { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Queues = await queueStateRepository.ListCurrentAsync(cancellationToken);
}

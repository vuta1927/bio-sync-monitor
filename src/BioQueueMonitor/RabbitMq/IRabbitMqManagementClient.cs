namespace BioQueueMonitor.RabbitMq;

internal interface IRabbitMqManagementClient
{
    Task<RabbitMqOverview> GetOverviewAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListVhostsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<QueueSample>> ListQueuesAsync(string? vhost, CancellationToken cancellationToken);
}

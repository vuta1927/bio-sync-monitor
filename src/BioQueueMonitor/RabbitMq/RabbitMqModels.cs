namespace BioQueueMonitor.RabbitMq;

internal sealed record RabbitMqOverview(string RabbitMqVersion, string ClusterName);

internal enum ManagementApiErrorKind
{
    Request,
    Http,
    Parse,
}

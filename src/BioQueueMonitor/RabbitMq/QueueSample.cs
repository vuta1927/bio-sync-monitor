namespace BioQueueMonitor.RabbitMq;

internal sealed record QueueSample(
    string Vhost,
    string Name,
    long Messages,
    long MessagesReady,
    long MessagesUnacked,
    int Consumers,
    double PublishRate,
    double DeliverRate,
    double AckRate,
    long? PublishTotal,
    bool IsDlq = false);

namespace BioQueueMonitor.Data.Repositories;

internal sealed record QueueSampleRow(
    string Vhost,
    string Queue,
    long Messages,
    long MessagesReady,
    long MessagesUnacked,
    int Consumers,
    long? PublishTotal,
    double PublishRate,
    double DeliverRate,
    double AckRate,
    bool IsDlq);

internal readonly record struct QueueStateKey(string Vhost, string Queue);

internal sealed record PreviousQueueStateRow(
    DateTimeOffset LastTs,
    long Messages,
    long MessagesReady,
    long MessagesUnacked,
    int Consumers,
    long? PublishTotal,
    bool IsDlq);

internal sealed record CurrentQueueRow(
    string Vhost,
    string Queue,
    DateTimeOffset LastTs,
    long Messages,
    long MessagesReady,
    long MessagesUnacked,
    int Consumers,
    double PublishRate,
    double DeliverRate,
    double AckRate,
    bool IsDlq);

internal sealed record DlqEventRow(
    DateTimeOffset Ts,
    string Vhost,
    string Queue,
    long Delta,
    long TotalMessages,
    string DetectMethod);

internal sealed record DlqDailyCountRow(DateTimeOffset Day, decimal TotalDelta, long Events);

internal sealed record AlertRow(
    long? Id,
    string DedupKey,
    string Rule,
    string? Vhost,
    string? Queue,
    string State,
    string Severity,
    DateTimeOffset FirstSeen,
    DateTimeOffset? StartedAt,
    DateTimeOffset LastSeen,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset? LastNotifiedAt,
    int NotifyCount,
    long EventTotal,
    string LabelsJson,
    string AnnotationsJson);

internal sealed record NotificationRow(
    DateTimeOffset Ts,
    string Channel,
    string Kind,
    long[] AlertIds,
    string Status,
    string? Error,
    string? Preview);

internal sealed record OverrideRow(
    long Id,
    string? Vhost,
    string QueuePattern,
    string? Rule,
    bool AlertsEnabled,
    string ParamsJson,
    string? Note,
    DateTimeOffset UpdatedAt,
    string? UpdatedBy);

internal sealed record PeriodSummaryRow(
    DateTime Period,
    long DlqEvents,
    decimal DlqDelta,
    long Alerts);

internal sealed record TopQueueRow(
    string? Vhost,
    string? Queue,
    long DlqEvents,
    decimal DlqDelta,
    long Incidents,
    decimal FiringSeconds);

internal sealed record AlertFiringMinutesRow(
    string Rule,
    long Incidents,
    decimal FiringMinutes);

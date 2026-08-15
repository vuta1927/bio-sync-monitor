namespace BioQueueMonitor.Data.Repositories;

internal static class DatabaseTimestamp
{
    public static DateTimeOffset ToUtc(DateTimeOffset value) => value.ToUniversalTime();

    public static DateTimeOffset? ToUtc(DateTimeOffset? value) =>
        value?.ToUniversalTime();

    public static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public static DateTimeOffset? ToOffset(DateTime? value) =>
        value is null ? null : ToOffset(value.Value);
}

internal sealed class QueueStateDatabaseRow
{
    public string Vhost { get; set; } = string.Empty;
    public string Queue { get; set; } = string.Empty;
    public DateTime LastTs { get; set; }
    public long Messages { get; set; }
    public long MessagesReady { get; set; }
    public long MessagesUnacked { get; set; }
    public int Consumers { get; set; }
    public long? PublishTotal { get; set; }
    public bool IsDlq { get; set; }
    public double PublishRate { get; set; }
    public double DeliverRate { get; set; }
    public double AckRate { get; set; }
}

internal sealed class DlqEventDatabaseRow
{
    public DateTime Ts { get; set; }
    public string Vhost { get; set; } = string.Empty;
    public string Queue { get; set; } = string.Empty;
    public long Delta { get; set; }
    public long TotalMessages { get; set; }
    public string DetectMethod { get; set; } = string.Empty;
}

internal sealed class DlqDailyCountDatabaseRow
{
    public DateTime Day { get; set; }
    public decimal TotalDelta { get; set; }
    public long Events { get; set; }
}

internal sealed class AlertDatabaseRow
{
    public long? Id { get; set; }
    public string DedupKey { get; set; } = string.Empty;
    public string Rule { get; set; } = string.Empty;
    public string? Vhost { get; set; }
    public string? Queue { get; set; }
    public string State { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public DateTime FirstSeen { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime LastSeen { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public DateTime? LastNotifiedAt { get; set; }
    public int NotifyCount { get; set; }
    public long EventTotal { get; set; }
    public string LabelsJson { get; set; } = string.Empty;
    public string AnnotationsJson { get; set; } = string.Empty;
}

internal sealed class NotificationDatabaseRow
{
    public DateTime Ts { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public long[] AlertIds { get; set; } = [];
    public string Status { get; set; } = string.Empty;
    public string? Error { get; set; }
    public string? Preview { get; set; }
}

internal sealed class OverrideDatabaseRow
{
    public long Id { get; set; }
    public string? Vhost { get; set; }
    public string QueuePattern { get; set; } = string.Empty;
    public string? Rule { get; set; }
    public bool AlertsEnabled { get; set; }
    public string ParamsJson { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

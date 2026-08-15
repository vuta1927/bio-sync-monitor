using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Alerts;

/// <summary>One alert transition awaiting delivery to a channel.</summary>
internal enum NotificationKind
{
    Firing,
    Repeat,
    Resolved,
}

internal sealed record Notification(NotificationKind Kind, AlertRow Alert);

using System.Collections.Immutable;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Bounded notification buffer: separates enqueue/snapshot from the dispatcher worker's
/// timing loop. A guarded list (not a channel/queue) backs the buffer because flushing
/// needs to atomically snapshot-and-clear the whole buffer under one lock — mirrors the
/// Python source's rationale for using a plain guarded list over <c>asyncio.Queue</c>.
/// </summary>
internal sealed class NotificationBuffer(TimeProvider timeProvider) : IDisposable
{
    internal const int MaxSize = 500;

    private readonly List<(DateTimeOffset EnqueuedAt, Notification Notification)> buffer = [];
    private readonly SemaphoreSlim gate = new(1, 1);

    public int DroppedCount { get; private set; }

    /// <summary>Current buffered count, for tests/diagnostics. Not lock-free — snapshot only.</summary>
    public int Count => buffer.Count;

    /// <summary>Most recently enqueued notification still buffered, for tests/diagnostics.</summary>
    public Notification? Last => buffer.Count > 0 ? buffer[^1].Notification : null;

    public async Task EnqueueAsync(IReadOnlyCollection<Notification> notifications, CancellationToken cancellationToken)
    {
        if (notifications.Count == 0)
        {
            return;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = timeProvider.GetUtcNow();
            foreach (var notification in notifications)
            {
                if (buffer.Count >= MaxSize)
                {
                    buffer.RemoveAt(0);
                    DroppedCount++;
                }

                buffer.Add((now, notification));
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Snapshot-and-clear the buffer if a flush is due: <paramref name="force"/> (shutdown
    /// drain), the oldest item's age has reached <paramref name="batchWindowSeconds"/>
    /// (re-read live on every call — a shortened window takes effect immediately), or the
    /// buffer has reached <paramref name="countThreshold"/> items. Returns an empty array
    /// when nothing is due.
    /// </summary>
    public async Task<ImmutableArray<Notification>> SnapshotIfDueAsync(
        bool force,
        int batchWindowSeconds,
        int countThreshold,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (buffer.Count == 0)
            {
                return [];
            }

            var oldestAge = (timeProvider.GetUtcNow() - buffer[0].EnqueuedAt).TotalSeconds;
            var due = force || oldestAge >= batchWindowSeconds || buffer.Count >= countThreshold;
            if (!due)
            {
                return [];
            }

            var batch = buffer.Select(item => item.Notification).ToImmutableArray();
            buffer.Clear();
            return batch;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}

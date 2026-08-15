namespace BioQueueMonitor.Alerts;

/// <summary>
/// Async token bucket for outbound channel sends (Telegram: ~20/min to a group).
///
/// <paramref name="clock"/>/<paramref name="sleep"/> are injectable so tests can advance
/// time deterministically without real wall-clock waits — mirrors the Python source's
/// <c>clock</c>/<c>sleep</c> constructor parameters exactly (a fake <c>sleep</c> advances
/// the same clock its paired fake <c>clock</c> reports).
/// </summary>
internal sealed class RateLimiter(
    int maxPerMinute,
    double minSpacingSeconds = 3.0,
    Func<DateTimeOffset>? clock = null,
    Func<TimeSpan, CancellationToken, Task>? sleep = null) : IDisposable
{
    private readonly Func<DateTimeOffset> clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Func<TimeSpan, CancellationToken, Task> sleep = sleep ?? ((span, ct) => Task.Delay(span, ct));
    private readonly double refillRatePerSecond = maxPerMinute / 60.0;
    private readonly SemaphoreSlim gate = new(1, 1);
    private double tokens = maxPerMinute;
    private DateTimeOffset? lastRefill;
    private DateTimeOffset? lastAcquire;

    public async Task AcquireAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var now = clock();
                if (lastRefill is { } previousRefill)
                {
                    tokens = Math.Min(maxPerMinute, tokens + (now - previousRefill).TotalSeconds * refillRatePerSecond);
                }

                lastRefill = now;

                var spacingRemaining = lastAcquire is { } previousAcquire
                    ? minSpacingSeconds - (now - previousAcquire).TotalSeconds
                    : 0.0;

                if (tokens >= 1 && spacingRemaining <= 0)
                {
                    tokens -= 1;
                    lastAcquire = now;
                    return;
                }

                var tokenWait = tokens < 1 ? (1 - tokens) / refillRatePerSecond : 0.0;
                var wait = Math.Max(Math.Max(spacingRemaining, tokenWait), 0.05);
                await sleep(TimeSpan.FromSeconds(wait), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}

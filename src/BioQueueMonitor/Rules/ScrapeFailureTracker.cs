using System.Collections.Immutable;

namespace BioQueueMonitor.Rules;

internal sealed class ScrapeFailureTracker
{
    public const string RuleName = "monitor_scrape_failed";
    public const string ClusterLabel = "cluster";
    private readonly Lock sync = new();
    private int consecutive;
    private bool initialized;

    public ScrapeFailureTracker()
    {
    }

    public ScrapeFailureTracker(int consecutive)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(consecutive);
        this.consecutive = consecutive;
        initialized = true;
    }

    public int Consecutive
    {
        get
        {
            lock (sync) return consecutive;
        }
    }

    public void Initialize(int consecutiveFailures)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(consecutiveFailures);
        lock (sync)
        {
            if (initialized)
            {
                throw new InvalidOperationException("Scrape failure tracker is already initialized.");
            }

            consecutive = consecutiveFailures;
            initialized = true;
        }
    }

    public void RecordFailure()
    {
        lock (sync)
        {
            initialized = true;
            consecutive++;
        }
    }

    public void RecordSuccess()
    {
        lock (sync)
        {
            initialized = true;
            consecutive = 0;
        }
    }

    public IReadOnlyList<Condition> Evaluate(
        int threshold,
        DateTimeOffset observedAt,
        string? lastError)
    {
        var current = Consecutive;
        if (current < threshold)
        {
            return [];
        }

        return
        [
            new Condition(
                RuleKeys.Create(RuleName, ClusterLabel, ClusterLabel),
                RuleName,
                "critical",
                ClusterLabel,
                ClusterLabel,
                ImmutableDictionary<string, string>.Empty.Add("rule", RuleName),
                RuleAnnotations.Values(
                    ("consecutive", current),
                    ("last_error", Truncate(lastError, 500))),
                observedAt)
        ];
    }

    private static string Truncate(string? value, int maximumLength)
    {
        var text = value ?? string.Empty;
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }
}

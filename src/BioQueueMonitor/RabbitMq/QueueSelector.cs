using BioQueueMonitor.Configuration;

namespace BioQueueMonitor.RabbitMq;

internal sealed record QueueSelection(IReadOnlyList<QueueSample> Selected, int ExcludedCount);

internal static class QueueSelector
{
    public static QueueSelection Select(IEnumerable<QueueSample> samples, RuntimeConfig config)
    {
        var selected = new List<QueueSample>();
        var excluded = 0;
        foreach (var sample in samples)
        {
            var keep = config.AutoDiscover
                ? GlobMatcher.IsMatchAny(sample.Name, config.IncludePatterns) &&
                  !GlobMatcher.IsMatchAny(sample.Name, config.ExcludePatterns)
                : config.IncludePatterns.Contains(sample.Name, StringComparer.Ordinal);
            if (!keep)
            {
                excluded++;
                continue;
            }
            selected.Add(sample with { IsDlq = GlobMatcher.IsMatchAny(sample.Name, config.DlqPatterns) });
        }
        return new QueueSelection(selected, excluded);
    }
}

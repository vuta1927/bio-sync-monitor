using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Rules;

internal static class DlqGrowthRule
{
    public const string Name = "dlq_growth";

    public static (IReadOnlyList<Condition> Conditions, IReadOnlyList<DlqEventRow> Events) Evaluate(
        IEnumerable<QueueSample> samples,
        IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow> previous,
        Func<QueueSample, RuleParameters?> parametersFor,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        var conditions = new List<Condition>();
        var events = new List<DlqEventRow>();
        foreach (var sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sample.IsDlq)
            {
                continue;
            }

            var parameters = parametersFor(sample);
            if (parameters is null || !parameters.Enabled ||
                !previous.TryGetValue(new QueueStateKey(sample.Vhost, sample.Name), out var prior) ||
                !TryDetectDelta(sample, prior, out var delta, out var method) ||
                delta < parameters.GetInt("min_delta", 1))
            {
                continue;
            }

            events.Add(new DlqEventRow(
                observedAt, sample.Vhost, sample.Name, delta, sample.Messages, method));
            conditions.Add(new Condition(
                RuleKeys.Create(Name, sample.Vhost, sample.Name),
                Name,
                "warning",
                sample.Vhost,
                sample.Name,
                RuleAnnotations.Labels(Name, sample.Vhost, sample.Name),
                RuleAnnotations.Values(
                    ("delta", delta),
                    ("total_messages", sample.Messages),
                    ("method", method),
                    ("override_applied", parameters.OverrideApplied)),
                observedAt));
        }

        return (conditions, events);
    }

    private static bool TryDetectDelta(
        QueueSample sample,
        PreviousQueueStateRow previous,
        out long delta,
        out string method)
    {
        if (previous.PublishTotal is not null && sample.PublishTotal is not null)
        {
            delta = sample.PublishTotal.Value - previous.PublishTotal.Value;
            method = "publish_counter";
            return delta > 0;
        }

        delta = sample.Messages - previous.Messages;
        method = "depth_delta";
        return delta > 0;
    }
}

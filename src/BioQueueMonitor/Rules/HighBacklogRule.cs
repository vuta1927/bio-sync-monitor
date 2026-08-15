using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Rules;

internal static class HighBacklogRule
{
    public const string Name = "high_backlog";

    public static IReadOnlyList<Condition> Evaluate(
        IEnumerable<QueueSample> samples,
        Func<QueueSample, RuleParameters?> parametersFor,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        var conditions = new List<Condition>();
        foreach (var sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sample.IsDlq)
            {
                continue;
            }

            var parameters = parametersFor(sample);
            if (parameters is null || !parameters.Enabled)
            {
                continue;
            }

            var threshold = parameters.GetInt("threshold", 5000);
            if (sample.MessagesReady <= threshold)
            {
                continue;
            }

            conditions.Add(new Condition(
                RuleKeys.Create(Name, sample.Vhost, sample.Name),
                Name,
                "warning",
                sample.Vhost,
                sample.Name,
                RuleAnnotations.Labels(Name, sample.Vhost, sample.Name),
                RuleAnnotations.Values(
                    ("messages_ready", sample.MessagesReady),
                    ("threshold", threshold),
                    ("for_minutes", parameters.GetNullableInt("for_minutes")),
                    ("override_applied", parameters.OverrideApplied)),
                observedAt));
        }

        return conditions;
    }
}

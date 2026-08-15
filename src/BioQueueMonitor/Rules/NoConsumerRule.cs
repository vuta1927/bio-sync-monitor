using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Rules;

internal static class NoConsumerRule
{
    public const string Name = "no_consumer_backlog";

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

            var minimumReady = parameters.GetInt("min_ready", 1);
            if (sample.Consumers != 0 || sample.MessagesReady < minimumReady)
            {
                continue;
            }

            conditions.Add(new Condition(
                RuleKeys.Create(Name, sample.Vhost, sample.Name),
                Name,
                "critical",
                sample.Vhost,
                sample.Name,
                RuleAnnotations.Labels(Name, sample.Vhost, sample.Name),
                RuleAnnotations.Values(
                    ("messages_ready", sample.MessagesReady),
                    ("messages", sample.Messages),
                    ("consumers", sample.Consumers),
                    ("for_minutes", parameters.GetNullableInt("for_minutes")),
                    ("override_applied", parameters.OverrideApplied)),
                observedAt));
        }

        return conditions;
    }
}

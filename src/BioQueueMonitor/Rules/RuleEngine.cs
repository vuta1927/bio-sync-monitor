using System.Collections.Immutable;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Rules;

internal sealed class RuleEngine(
    IDlqEventWriter dlqEventWriter,
    ScrapeFailureTracker scrapeFailureTracker)
{
    public async Task<EvaluationResult> EvaluateAsync(
        RuleEvaluationInput input,
        IReadOnlyCollection<OverrideRow> overrides,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var config = input.Config.Runtime;
        if (!input.Success)
        {
            scrapeFailureTracker.RecordFailure();
            var scrapeConditions = config.RuleScrapeFailEnabled
                ? scrapeFailureTracker.Evaluate(
                    config.RuleScrapeFailAfter,
                    input.ObservedAt,
                    input.Error)
                : [];
            return EvaluationResult.FrozenWith(scrapeConditions);
        }

        scrapeFailureTracker.RecordSuccess();
        var resolver = OverrideResolver.Build(overrides);
        var conditions = ImmutableArray.CreateBuilder<Condition>();
        var events = ImmutableArray.CreateBuilder<DlqEventRow>();
        var inScope = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);

        if (config.RuleNoConsumerEnabled)
        {
            var global = RuleParameters.FromInts(
                ("min_ready", config.RuleNoConsumerMinReady),
                ("for_minutes", config.RuleNoConsumerForMinutes));
            RuleParameters? Resolve(QueueSample sample) => resolver.Resolve(
                sample.Vhost, sample.Name, NoConsumerRule.Name, global);
            conditions.AddRange(NoConsumerRule.Evaluate(
                input.Samples, Resolve, input.ObservedAt, cancellationToken));
            AddScope(input.Samples, NoConsumerRule.Name, Resolve, false, inScope, cancellationToken);
        }

        if (config.RuleHighBacklogEnabled)
        {
            var global = RuleParameters.FromInts(
                ("threshold", config.RuleHighBacklogThreshold),
                ("for_minutes", config.RuleHighBacklogForMinutes));
            RuleParameters? Resolve(QueueSample sample) => resolver.Resolve(
                sample.Vhost, sample.Name, HighBacklogRule.Name, global);
            conditions.AddRange(HighBacklogRule.Evaluate(
                input.Samples, Resolve, input.ObservedAt, cancellationToken));
            AddScope(input.Samples, HighBacklogRule.Name, Resolve, false, inScope, cancellationToken);
        }

        if (config.RuleDlqEnabled)
        {
            var global = RuleParameters.FromInts(("min_delta", config.RuleDlqMinDelta));
            RuleParameters? Resolve(QueueSample sample) => resolver.Resolve(
                sample.Vhost, sample.Name, DlqGrowthRule.Name, global);
            var (dlqConditions, dlqEvents) = DlqGrowthRule.Evaluate(
                input.Samples,
                input.Previous,
                Resolve,
                input.ObservedAt,
                cancellationToken);
            conditions.AddRange(dlqConditions);
            events.AddRange(dlqEvents);
            AddScope(input.Samples, DlqGrowthRule.Name, Resolve, true, inScope, cancellationToken);
        }

        if (config.RuleScrapeFailEnabled)
        {
            inScope.Add(RuleKeys.Create(
                ScrapeFailureTracker.RuleName,
                ScrapeFailureTracker.ClusterLabel,
                ScrapeFailureTracker.ClusterLabel));
        }

        if (events.Count > 0)
        {
            await dlqEventWriter.WriteAsync(events, cancellationToken);
        }

        return new EvaluationResult(
            conditions.ToImmutable(),
            events.ToImmutable(),
            false,
            inScope.ToImmutable());
    }

    private static void AddScope(
        IEnumerable<QueueSample> samples,
        string rule,
        Func<QueueSample, RuleParameters?> parametersFor,
        bool dlq,
        ImmutableHashSet<string>.Builder inScope,
        CancellationToken cancellationToken)
    {
        foreach (var sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sample.IsDlq == dlq && parametersFor(sample) is not null)
            {
                inScope.Add(RuleKeys.Create(rule, sample.Vhost, sample.Name));
            }
        }
    }
}

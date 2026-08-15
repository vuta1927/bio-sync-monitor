using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.Rules;

internal sealed record RuleEvaluationInput(
    bool Success,
    DateTimeOffset ObservedAt,
    EffectiveConfig Config,
    IReadOnlyList<QueueSample> Samples,
    IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow> Previous,
    string? Error = null);

using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Polling;

internal sealed record PollResult(
    bool Ok,
    DateTimeOffset Timestamp,
    EffectiveConfig Config,
    IReadOnlyList<QueueSample> Samples,
    IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow> Previous,
    int ExcludedCount,
    string? Error,
    int DurationMs,
    int ConsecutiveFailures);

internal sealed record PollCycleOutcome(PollResult Poll, EvaluationResult Evaluation);

using System.Text.RegularExpressions;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Polling;

internal sealed partial class PollCycle(
    IRabbitMqManagementClient rabbitMq,
    IPollPersistence persistence,
    IOverrideSource overrides,
    RuleEngine ruleEngine,
    TimeProvider timeProvider)
{
    private int consecutiveFailures;

    public async Task<PollCycleOutcome> ExecuteAsync(
        EffectiveConfig config,
        CancellationToken cancellationToken)
    {
        var observedAt = timeProvider.GetUtcNow();
        var startedAt = timeProvider.GetTimestamp();
        PollResult poll;
        try
        {
            var raw = new List<QueueSample>();
            var vhosts = config.Runtime.Vhosts.IsEmpty
                ? new string?[] { null }
                : config.Runtime.Vhosts.Select(value => (string?)value);
            foreach (var vhost in vhosts)
            {
                raw.AddRange(await rabbitMq.ListQueuesAsync(vhost, cancellationToken));
            }

            var selection = QueueSelector.Select(raw, config.Runtime);
            var previous = await persistence.LoadPreviousAsync(cancellationToken);
            var rows = selection.Selected.Select(ToRow).ToArray();
            var duration = await persistence.PersistSuccessAsync(
                observedAt,
                rows,
                () => ElapsedMilliseconds(startedAt),
                cancellationToken);
            Interlocked.Exchange(ref consecutiveFailures, 0);
            poll = new PollResult(
                true,
                observedAt,
                config,
                selection.Selected,
                previous,
                selection.ExcludedCount,
                null,
                duration,
                0);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var failures = Interlocked.Increment(ref consecutiveFailures);
            var duration = ElapsedMilliseconds(startedAt);
            var error = SafeError(exception);
            try
            {
                await persistence.RecordFailureAsync(
                    observedAt, duration, error, cancellationToken);
            }
            catch (Exception recordException) when (recordException is not OperationCanceledException)
            {
                // The poll failure remains authoritative when its audit write also fails.
            }

            poll = new PollResult(
                false,
                observedAt,
                config,
                [],
                new Dictionary<QueueStateKey, PreviousQueueStateRow>(),
                0,
                error,
                duration,
                failures);
        }

        var currentOverrides = await overrides.ListAllAsync(cancellationToken);
        var evaluation = await ruleEngine.EvaluateAsync(
            new RuleEvaluationInput(
                poll.Ok,
                poll.Timestamp,
                poll.Config,
                poll.Samples,
                poll.Previous,
                poll.Error),
            currentOverrides,
            cancellationToken);
        return new PollCycleOutcome(poll, evaluation);
    }

    private int ElapsedMilliseconds(long startedAt) => (int)Math.Clamp(
        timeProvider.GetElapsedTime(startedAt).TotalMilliseconds,
        0,
        int.MaxValue);

    private static QueueSampleRow ToRow(QueueSample sample) => new(
        sample.Vhost,
        sample.Name,
        sample.Messages,
        sample.MessagesReady,
        sample.MessagesUnacked,
        sample.Consumers,
        sample.PublishTotal,
        sample.PublishRate,
        sample.DeliverRate,
        sample.AckRate,
        sample.IsDlq);

    private static string SafeError(Exception exception)
    {
        var bounded = exception.Message.Replace('\r', ' ').Replace('\n', ' ');
        bounded = SecretAssignment().Replace(bounded, "$1=[redacted]");
        bounded = UriCredentials().Replace(bounded, "$1[redacted]@");
        return bounded.Length <= 500 ? bounded : bounded[..500];
    }

    [GeneratedRegex("(?i)(password|token|authorization)\\s*[=:]\\s*[^;,&\\s]+")]
    private static partial Regex SecretAssignment();

    [GeneratedRegex("(://)[^/@\\s]+@")]
    private static partial Regex UriCredentials();
}

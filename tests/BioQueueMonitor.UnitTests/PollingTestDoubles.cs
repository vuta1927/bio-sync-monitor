using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.UnitTests;

internal sealed class StubRabbitMqClient : IRabbitMqManagementClient
{
    public Func<string?, CancellationToken, Task<IReadOnlyList<QueueSample>>> ListQueues { get; set; } =
        (_, _) => Task.FromResult<IReadOnlyList<QueueSample>>([]);

    public Task<IReadOnlyList<QueueSample>> ListQueuesAsync(
        string? vhost,
        CancellationToken cancellationToken) => ListQueues(vhost, cancellationToken);

    public Task<RabbitMqOverview> GetOverviewAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> ListVhostsAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

internal sealed class StubPollPersistence : IPollPersistence
{
    public IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow> Previous { get; set; } =
        new Dictionary<QueueStateKey, PreviousQueueStateRow>();
    public IReadOnlyCollection<QueueSampleRow>? Persisted { get; private set; }
    public int FailureWrites { get; private set; }
    public string? FailureError { get; private set; }

    public Task<IReadOnlyDictionary<QueueStateKey, PreviousQueueStateRow>> LoadPreviousAsync(
        CancellationToken cancellationToken) => Task.FromResult(Previous);

    public Task<int> PersistSuccessAsync(
        DateTimeOffset timestamp,
        IReadOnlyCollection<QueueSampleRow> samples,
        Func<int> elapsedMilliseconds,
        CancellationToken cancellationToken)
    {
        Persisted = samples;
        return Task.FromResult(elapsedMilliseconds());
    }

    public Task RecordFailureAsync(
        DateTimeOffset timestamp,
        int durationMs,
        string error,
        CancellationToken cancellationToken)
    {
        FailureWrites++;
        FailureError = error;
        return Task.CompletedTask;
    }

    public Task<int> LeadingFailureCountAsync(CancellationToken cancellationToken) =>
        Task.FromResult(0);
}

internal sealed class StubOverrideSource : IOverrideSource
{
    public Task<IReadOnlyList<OverrideRow>> ListAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OverrideRow>>([]);
}

internal sealed class StubDlqWriter : IDlqEventWriter
{
    public Task WriteAsync(
        IReadOnlyCollection<DlqEventRow> events,
        CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class StubConfigProvider(EffectiveConfig config) : IConfigSnapshotProvider
{
    public int ReloadCount { get; private set; }
    public EffectiveConfig Get() => config;
    public Task<EffectiveConfig> ReloadAsync(CancellationToken cancellationToken)
    {
        ReloadCount++;
        return Task.FromResult(config);
    }
}

internal sealed class StubAdvisoryLock(bool acquired = true) : IAdvisoryLock
{
    public int Attempts { get; private set; }
    public Task<bool> TryAcquireAsync(CancellationToken cancellationToken)
    {
        Attempts++;
        return Task.FromResult(acquired);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal static class PollingTestFactory
{
    public static EffectiveConfig Config(RuntimeConfig? runtime = null) =>
        new(runtime ?? new RuntimeConfig(), 7, "test");

    public static PollCycle Cycle(
        StubRabbitMqClient rabbit,
        StubPollPersistence persistence,
        ScrapeFailureTracker? tracker = null) => new(
            rabbit,
            persistence,
            new StubOverrideSource(),
            new RuleEngine(new StubDlqWriter(), tracker ?? new ScrapeFailureTracker()),
            TimeProvider.System);
}

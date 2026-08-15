using BioQueueMonitor.Alerts;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Rules;

namespace BioQueueMonitor.Polling;

internal sealed class PollCoordinator(
    IAdvisoryLock advisoryLock,
    IConfigSnapshotProvider config,
    PollCycle cycle,
    AlertLifecycleCoordinator? alerts = null) : IDisposable
{
    private readonly SemaphoreSlim localGate = new(1, 1);
    private PollCycleOutcome? lastOutcome;

    public PollResult? LastResult => Volatile.Read(ref lastOutcome)?.Poll;
    public EvaluationResult? LastEvaluation => Volatile.Read(ref lastOutcome)?.Evaluation;

    public async Task<PollCycleOutcome?> RunScheduledAsync(CancellationToken cancellationToken)
    {
        await localGate.WaitAsync(cancellationToken);
        try
        {
            return await RunOwnedAsync(cancellationToken);
        }
        finally
        {
            localGate.Release();
        }
    }

    public async Task<PollCycleOutcome?> TriggerManualAsync(CancellationToken cancellationToken)
    {
        if (!localGate.Wait(0, cancellationToken))
        {
            return null;
        }

        try
        {
            return await RunOwnedAsync(cancellationToken);
        }
        finally
        {
            localGate.Release();
        }
    }

    private async Task<PollCycleOutcome?> RunOwnedAsync(CancellationToken cancellationToken)
    {
        if (!await advisoryLock.TryAcquireAsync(cancellationToken))
        {
            return null;
        }

        var snapshot = await config.ReloadAsync(cancellationToken);
        var outcome = await cycle.ExecuteAsync(snapshot, cancellationToken);
        Volatile.Write(ref lastOutcome, outcome);

        if (alerts is not null)
        {
            await alerts.ReconcileAsync(
                outcome.Evaluation.Conditions,
                outcome.Evaluation.Frozen,
                outcome.Poll.Timestamp,
                snapshot.Runtime,
                outcome.Evaluation.InScopeKeys,
                cancellationToken);
        }

        return outcome;
    }

    public void Dispose()
    {
        localGate.Dispose();
        GC.SuppressFinalize(this);
    }
}

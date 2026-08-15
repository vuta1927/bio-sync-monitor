namespace BioQueueMonitor.Configuration;

internal interface IConfigSnapshotProvider
{
    EffectiveConfig Get();

    Task<EffectiveConfig> ReloadAsync(CancellationToken cancellationToken);
}

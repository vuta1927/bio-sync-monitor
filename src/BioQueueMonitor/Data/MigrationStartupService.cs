using BioQueueMonitor.Configuration;

namespace BioQueueMonitor.Data;

internal sealed class MigrationStartupService(
    MigrationRunner migrations,
    ConfigService configService) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await migrations.RunAsync(cancellationToken);
        await configService.SeedIfAbsentAsync(cancellationToken);
        await configService.ReloadAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

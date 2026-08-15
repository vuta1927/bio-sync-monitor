using BioQueueMonitor.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BioQueueMonitor.Data;

internal static class DataRegistrationExtensions
{
    public static IServiceCollection AddMonitorData(
        this IServiceCollection services,
        IHostEnvironment environment)
    {
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<SettingsOptions>>().Value;
            return NpgsqlDataSource.Create(PostgresConnectionString.Normalize(settings.DatabaseUrl));
        });
        services.AddSingleton<MigrationRunner>();
        services.AddSingleton<Repositories.ConfigRepository>();
        services.AddSingleton<Repositories.IConfigRepository>(provider =>
            provider.GetRequiredService<Repositories.ConfigRepository>());
        services.AddSingleton<Repositories.SnapshotRepository>();
        services.AddSingleton<Repositories.QueueStateRepository>();
        services.AddSingleton<Repositories.PollRunRepository>();
        services.AddSingleton<Repositories.DlqEventRepository>();
        services.AddSingleton<Repositories.AlertRepository>();
        services.AddSingleton<Repositories.NotificationRepository>();
        services.AddSingleton<Repositories.OverrideRepository>();
        services.AddSingleton<Repositories.ReportRepository>();
        services.AddSingleton<Repositories.PollPersistence>();
        services.AddSingleton<Repositories.IPollPersistence>(provider =>
            provider.GetRequiredService<Repositories.PollPersistence>());
        services.AddSingleton<ConfigService>();
        services.AddSingleton<IConfigSnapshotProvider>(provider =>
            provider.GetRequiredService<ConfigService>());
        if (!environment.IsEnvironment("Testing"))
        {
            services.AddHostedService<MigrationStartupService>();
        }
        return services;
    }
}

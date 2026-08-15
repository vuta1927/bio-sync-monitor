using System.Net.Http.Headers;
using System.Text;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Polling;
using BioQueueMonitor.RabbitMq;
using BioQueueMonitor.Rules;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Workers;

internal static class WorkerRegistrationExtensions
{
    public static IServiceCollection AddMonitorWorkers(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddHttpClient<IRabbitMqManagementClient, RabbitMqManagementClient>((provider, client) =>
        {
            var settings = provider.GetRequiredService<IOptions<SettingsOptions>>().Value;
            client.BaseAddress = new Uri(settings.RabbitMqManagementUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(settings.PollTimeoutSeconds);
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                $"{settings.RabbitMqUser}:{settings.RabbitMqPassword}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }).ConfigurePrimaryHttpMessageHandler(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<SettingsOptions>>().Value;
            return new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = settings.RabbitMqVerifyTls
                    ? null
                    : HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
            };
        });
        services.AddSingleton<ScrapeFailureTracker>();
        services.AddSingleton<IDlqEventWriter, DlqEventWriter>();
        services.AddSingleton<RuleEngine>();
        services.AddSingleton<IOverrideSource, OverrideSource>();
        services.AddSingleton<PollCycle>();
        services.AddSingleton<PollAdvisoryLock>();
        services.AddSingleton<IAdvisoryLock>(provider =>
            provider.GetRequiredService<PollAdvisoryLock>());
        services.AddSingleton<PollCoordinator>();

        if (!environment.IsEnvironment("Testing") && configuration.GetValue("Workers:Enabled", true))
        {
            services.AddHostedService<RuleTrackerInitializationService>();
            services.AddHostedService<PollWorker>();
            services.AddHostedService<RetentionWorker>();
        }

        return services;
    }
}

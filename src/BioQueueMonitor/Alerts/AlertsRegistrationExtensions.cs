using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Alerts;

internal static class AlertsRegistrationExtensions
{
    public static IServiceCollection AddMonitorAlerts(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddHttpClient<TelegramBotApiClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.telegram.org");
        });
        services.AddSingleton<ISmtpTransport, MailKitSmtpTransport>();
        services.AddSingleton<NotificationBuffer>();
        services.AddSingleton<IAlertPersistence>(provider =>
            new AlertRepositoryGateway(provider.GetRequiredService<Data.Repositories.AlertRepository>()));
        services.AddSingleton<INotificationAudit>(provider =>
            new NotificationRepositoryGateway(provider.GetRequiredService<Data.Repositories.NotificationRepository>()));
        services.AddSingleton<AlertLifecycleCoordinator>();
        services.AddSingleton<TestSender>();
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<SettingsOptions>>().Value;
            return new RateLimiter(settings.TelegramMaxMessagesPerMinute);
        });
        services.AddSingleton<AlertDispatcher>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<SettingsOptions>>().Value;
            var telegramClient = provider.GetRequiredService<TelegramBotApiClient>();
            var smtpTransport = provider.GetRequiredService<ISmtpTransport>();
            var telegramLimiter = provider.GetRequiredService<RateLimiter>();
            var displayTimeZoneId = settings.DisplayTimezone;

            IReadOnlyDictionary<string, IAlertChannel> BuildChannels(RuntimeConfig cfg) =>
                new Dictionary<string, IAlertChannel>
                {
                    ["telegram"] = new TelegramChannel(settings.TelegramBotToken, cfg.TelegramChatId, telegramClient),
                    ["smtp"] = new SmtpChannel(
                        cfg.SmtpHost,
                        cfg.SmtpPort,
                        settings.SmtpUser,
                        settings.SmtpPassword,
                        cfg.SmtpFrom,
                        cfg.SmtpRecipients,
                        settings.SmtpStartTls,
                        smtpTransport),
                };

            return new AlertDispatcher(
                provider.GetRequiredService<IConfigSnapshotProvider>(),
                provider.GetRequiredService<IAlertPersistence>(),
                provider.GetRequiredService<INotificationAudit>(),
                BuildChannels,
                new Dictionary<string, RateLimiter> { ["telegram"] = telegramLimiter },
                provider.GetRequiredService<TimeProvider>(),
                displayTimeZoneId,
                provider.GetRequiredService<ILogger<AlertDispatcher>>());
        });

        if (!environment.IsEnvironment("Testing") && configuration.GetValue("Workers:Enabled", true))
        {
            services.AddHostedService<DispatcherWorker>();
        }

        return services;
    }
}

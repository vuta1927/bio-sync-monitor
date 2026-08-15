using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>Captures every text handed to <see cref="IAlertChannel.SendAsync"/> instead of
/// contacting real Telegram/SMTP endpoints. Set <see cref="FailAlways"/> to make every send
/// throw <see cref="ChannelSendError"/>, exercising <c>AlertDispatcher</c>'s per-channel
/// failure isolation end to end.</summary>
internal sealed class FakeAlertChannel(string name) : IAlertChannel
{
    public string Name { get; } = name;

    public List<string> SentTexts { get; } = [];

    public int AttemptCount { get; private set; }

    public bool FailAlways { get; set; }

    public Task SendAsync(string text, string? targetOverride, CancellationToken cancellationToken)
    {
        AttemptCount++;
        if (FailAlways)
        {
            throw new ChannelSendError(500, "synthetic e2e channel failure");
        }

        SentTexts.Add(text);
        return Task.CompletedTask;
    }
}

/// <summary>Builds a real <see cref="AlertDispatcher"/> resolved from the app's own DI graph
/// (live config provider, alert/notification persistence, time provider, logger) with the
/// production Telegram/SMTP channels swapped for <paramref name="channels"/> — this is the
/// "WebApplicationFactory replaces external channels ... with fakes" requirement from phase
/// 06. Retry backoff is collapsed to zero delay so a failing fake channel's 1s/3s/9s retry
/// schedule never makes a test wait through real wall-clock time.</summary>
internal static class E2EDispatcherTestSupport
{
    public static AlertDispatcher BuildDispatcher(
        IServiceProvider provider,
        IReadOnlyDictionary<string, IAlertChannel> channels)
    {
        var settings = provider.GetRequiredService<IOptions<SettingsOptions>>().Value;
        return new AlertDispatcher(
            provider.GetRequiredService<IConfigSnapshotProvider>(),
            provider.GetRequiredService<IAlertPersistence>(),
            provider.GetRequiredService<INotificationAudit>(),
            _ => channels,
            new Dictionary<string, RateLimiter>(),
            provider.GetRequiredService<TimeProvider>(),
            settings.DisplayTimezone,
            provider.GetRequiredService<ILogger<AlertDispatcher>>(),
            (_, _) => Task.CompletedTask);
    }
}

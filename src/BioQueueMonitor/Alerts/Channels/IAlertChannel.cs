using System.Globalization;

namespace BioQueueMonitor.Alerts.Channels;

/// <summary>
/// Raised by an <see cref="IAlertChannel"/> when a send attempt fails. The dispatcher
/// (not the channel) owns the generic 1s/3s/9s transient-failure retry, so channels
/// only ever raise once per attempt.
/// </summary>
internal sealed class ChannelSendError(int? status, string description)
    : Exception(BuildMessage(status, description))
{
    public int? Status { get; } = status;

    public string Description { get; } = description;

    private static string BuildMessage(int? status, string description) =>
        $"channel send failed (status={status?.ToString(CultureInfo.InvariantCulture) ?? "none"}): {description}";
}

/// <summary>
/// Every delivery channel (Telegram, SMTP) implements this. <paramref name="targetOverride"/>
/// lets a test-send use an unsaved chat id / recipient list without touching stored config.
/// </summary>
internal interface IAlertChannel
{
    string Name { get; }

    Task SendAsync(string text, string? targetOverride, CancellationToken cancellationToken);
}

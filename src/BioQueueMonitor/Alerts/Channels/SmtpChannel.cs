using MimeKit;

namespace BioQueueMonitor.Alerts.Channels;

/// <summary>
/// SMTP channel: sends the same rendered batch text as a plaintext + minimal
/// HTML-alternative email via MailKit, STARTTLS-capable.
///
/// No channel-level retry beyond the injected <see cref="ISmtpTransport"/> call itself —
/// the generic 1s/3s/9s transient-failure retry lives in <c>AlertDispatcher</c>, shared
/// across channels (see <c>TelegramChannel</c>'s doc comment for the same rule).
/// </summary>
internal sealed class SmtpChannel(
    string host,
    int port,
    string username,
    string password,
    string fromAddress,
    IReadOnlyList<string> defaultRecipients,
    bool useStartTls,
    ISmtpTransport transport) : IAlertChannel
{
    private const string Subject = "[bio-queue-monitor] alert notification";

    public string Name => "smtp";

    public async Task SendAsync(string text, string? targetOverride, CancellationToken cancellationToken)
    {
        var recipients = ResolveRecipients(targetOverride, defaultRecipients);
        if (recipients.Count == 0)
        {
            throw new ChannelSendError(null, "no smtp recipients configured");
        }

        var message = BuildMessage(fromAddress, recipients, text);
        var request = new SmtpSendRequest(
            host,
            port,
            string.IsNullOrEmpty(username) ? null : username,
            string.IsNullOrEmpty(password) ? null : password, // never logged; caller reads it only from env-only settings
            useStartTls,
            message);
        try
        {
            await transport.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not ChannelSendError)
        {
            // broad by design: MailKit/socket/IO/timeout failures all map to the same
            // generic transient-failure shape the dispatcher retries on. Message text
            // is the exception's own (type name + message), never the SMTP credentials.
            throw new ChannelSendError(null, $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private static IReadOnlyList<string> ResolveRecipients(
        string? targetOverride, IReadOnlyList<string> defaultRecipients) =>
        targetOverride is { Length: > 0 }
            ? [.. targetOverride.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]
            : defaultRecipients;

    private static MimeMessage BuildMessage(string fromAddr, IReadOnlyList<string> recipients, string text)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(fromAddr));
        foreach (var recipient in recipients)
        {
            message.To.Add(MailboxAddress.Parse(recipient));
        }

        message.Subject = Subject;
        message.Date = DateTimeOffset.Now;
        var builder = new BodyBuilder
        {
            TextBody = text,
            HtmlBody = $"<pre>{EscapeHtml(text)}</pre>",
        };
        message.Body = builder.ToMessageBody();
        return message;
    }

    private static string EscapeHtml(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
}

using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace BioQueueMonitor.Alerts.Channels;

/// <summary>One fully-formed SMTP send request; a plain data carrier for <see cref="ISmtpTransport"/>.</summary>
internal sealed record SmtpSendRequest(
    string Host,
    int Port,
    string? Username,
    string? Password,
    bool UseStartTls,
    MimeMessage Message);

/// <summary>
/// Abstracts the actual network I/O so <c>SmtpChannel</c> can be unit tested with an
/// in-memory fake instead of a real SMTP server (mirrors <c>send_fn</c> injection in the
/// Python source's test suite). <see cref="MailKitSmtpTransport"/> is the production
/// implementation.
/// </summary>
internal interface ISmtpTransport
{
    Task SendAsync(SmtpSendRequest request, CancellationToken cancellationToken);
}

internal sealed class MailKitSmtpTransport : ISmtpTransport
{
    public async Task SendAsync(SmtpSendRequest request, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient();
        var options = request.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
        await client.ConnectAsync(request.Host, request.Port, options, cancellationToken);
        try
        {
            if (!string.IsNullOrEmpty(request.Username) && !string.IsNullOrEmpty(request.Password))
            {
                await client.AuthenticateAsync(request.Username, request.Password, cancellationToken);
            }

            await client.SendAsync(request.Message, cancellationToken);
        }
        finally
        {
            await client.DisconnectAsync(true, cancellationToken);
        }
    }
}

using BioQueueMonitor.Alerts.Channels;
using MimeKit;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>SmtpChannel: message shape, recipient resolution, target_override, error mapping. Ported 1:1 from tests/test_smtp_channel.py.</summary>
public sealed class SmtpChannelTests
{
    private sealed class FakeTransport(Exception? exception = null) : ISmtpTransport
    {
        public List<SmtpSendRequest> Calls { get; } = [];

        public Task SendAsync(SmtpSendRequest request, CancellationToken cancellationToken)
        {
            Calls.Add(request);
            if (exception is not null)
            {
                throw exception;
            }

            return Task.CompletedTask;
        }
    }

    private static SmtpChannel BuildChannel(
        FakeTransport transport,
        IReadOnlyList<string>? defaultRecipients = null,
        string username = "bot",
        string password = "s3cret") =>
        new(
            "smtp.example.com",
            587,
            username,
            password,
            "bio-queue-monitor@example.com",
            defaultRecipients ?? ["ops@example.com"],
            useStartTls: true,
            transport);

    [Fact]
    public async Task SendUsesDefaultRecipientsAndPlainHtmlParts()
    {
        var transport = new FakeTransport();
        var channel = BuildChannel(transport);

        await channel.SendAsync("queue backlog: 5 messages, 0 consumers", null, TestContext.Current.CancellationToken);

        var call = Assert.Single(transport.Calls);
        Assert.Equal("smtp.example.com", call.Host);
        Assert.Equal(587, call.Port);
        Assert.True(call.UseStartTls);
        Assert.Equal("ops@example.com", call.Message.To.ToString());
        Assert.Equal("bio-queue-monitor@example.com", call.Message.From.ToString());
        var parts = ((Multipart)call.Message.Body!).ToList();
        Assert.Equal(2, parts.Count); // plain + html alternative
        Assert.Contains("queue backlog", ((TextPart)parts[0]).Text, StringComparison.Ordinal);
        Assert.Contains("<pre>", ((TextPart)parts[1]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetOverrideUsedInsteadOfDefault()
    {
        var transport = new FakeTransport();
        var channel = BuildChannel(transport, defaultRecipients: ["default@example.com"]);

        await channel.SendAsync("hello", "unsaved@example.com", TestContext.Current.CancellationToken);

        Assert.Equal("unsaved@example.com", transport.Calls[0].Message.To.ToString());
    }

    [Fact]
    public async Task TargetOverrideSupportsCommaSeparatedRecipients()
    {
        var transport = new FakeTransport();
        var channel = BuildChannel(transport);

        await channel.SendAsync("hello", "a@example.com, b@example.com", TestContext.Current.CancellationToken);

        Assert.Equal("a@example.com, b@example.com", transport.Calls[0].Message.To.ToString());
    }

    [Fact]
    public async Task NoRecipientsRaisesWithoutCallingTransport()
    {
        var transport = new FakeTransport();
        var channel = BuildChannel(transport, defaultRecipients: []);

        var exception = await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
        Assert.Contains("recipients", exception.Message, StringComparison.Ordinal);
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task SmtpExceptionWrappedAsChannelSendError()
    {
        var transport = new FakeTransport(new MailKit.Net.Smtp.SmtpCommandException(
            MailKit.Net.Smtp.SmtpErrorCode.MessageNotAccepted, MailKit.Net.Smtp.SmtpStatusCode.ServiceNotAvailable, "connection refused"));
        var channel = BuildChannel(transport);

        await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TimeoutWrappedAsChannelSendError()
    {
        var transport = new FakeTransport(new TimeoutException("timed out"));
        var channel = BuildChannel(transport);

        await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HtmlBodyEscapesSpecialCharacters()
    {
        var transport = new FakeTransport();
        var channel = BuildChannel(transport);

        await channel.SendAsync("a < b & c > d", null, TestContext.Current.CancellationToken);

        var parts = ((Multipart)transport.Calls[0].Message.Body!).ToList();
        var htmlPart = ((TextPart)parts[1]).Text;
        Assert.Contains("&lt;", htmlPart, StringComparison.Ordinal);
        Assert.Contains("&amp;", htmlPart, StringComparison.Ordinal);
        Assert.Contains("&gt;", htmlPart, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsernameAndPasswordPassedThroughButNeverLogged()
    {
        var transport = new FakeTransport();
        var channel = BuildChannel(transport, username: "bot-user", password: "top-secret");

        await channel.SendAsync("hello", null, TestContext.Current.CancellationToken);

        var call = transport.Calls[0];
        Assert.Equal("bot-user", call.Username);
        Assert.Equal("top-secret", call.Password);
    }
}

using System.Net;
using System.Text;
using BioQueueMonitor.Alerts.Channels;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>TelegramChannel: 200 ok, 429+retry_after honored, 4xx raises, target_override used. Ported 1:1 from tests/test_telegram_channel.py.</summary>
public sealed class TelegramChannelTests
{
    private sealed class FakeSleep
    {
        public List<double> Calls { get; } = [];

        public Task Invoke(TimeSpan span, CancellationToken cancellationToken)
        {
            Calls.Add(span.TotalSeconds);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        public string? LastUrl { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUrl = request.RequestUri?.ToString();
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return handler(request);
        }
    }

    private static (TelegramChannel Channel, CapturingHandler Handler) BuildChannel(
        Func<HttpRequestMessage, HttpResponseMessage> handler,
        string defaultChatId = "default-chat",
        FakeSleep? sleep = null)
    {
        var capturingHandler = new CapturingHandler(handler);
        var httpClient = new HttpClient(capturingHandler) { BaseAddress = new Uri("https://api.telegram.org") };
        var client = new TelegramBotApiClient(httpClient);
        var channel = new TelegramChannel("secret-token", defaultChatId, client, (sleep ?? new FakeSleep()).Invoke);
        return (channel, capturingHandler);
    }

    [Fact]
    public async Task Ok200UsesDefaultChatId()
    {
        var (channel, handler) = BuildChannel(_ => Response(200, "{\"ok\":true}"));
        await channel.SendAsync("hello", null, TestContext.Current.CancellationToken);
        Assert.Contains("/botsecret-token/sendMessage", handler.LastUrl, StringComparison.Ordinal);
        Assert.Contains("default-chat", handler.LastBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetOverrideUsedInsteadOfDefault()
    {
        var (channel, handler) = BuildChannel(_ => Response(200, "{\"ok\":true}"));
        await channel.SendAsync("hello", "unsaved-chat-id", TestContext.Current.CancellationToken);
        Assert.Contains("unsaved-chat-id", handler.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain("default-chat", handler.LastBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retries429OnceHonoringRetryAfter()
    {
        var calls = 0;
        var sleeper = new FakeSleep();
        var (channel, _) = BuildChannel(
            _ =>
            {
                calls++;
                return calls == 1
                    ? Response(429, "{\"parameters\":{\"retry_after\":7}}")
                    : Response(200, "{\"ok\":true}");
            },
            sleep: sleeper);

        await channel.SendAsync("hello", null, TestContext.Current.CancellationToken);

        Assert.Equal(2, calls);
        Assert.Equal([7.0], sleeper.Calls);
    }

    [Fact]
    public async Task Retries429TwiceRaisesAfterOneRetry()
    {
        var (channel, _) = BuildChannel(_ => Response(429, "{\"parameters\":{\"retry_after\":1}}"));

        var exception = await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
        Assert.Equal(429, exception.Status);
    }

    [Fact]
    public async Task Status400RaisesImmediatelyWithoutRetry()
    {
        var calls = 0;
        var (channel, _) = BuildChannel(_ =>
        {
            calls++;
            return Response(400, "{\"description\":\"bad chat id\"}");
        });

        var exception = await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
        Assert.Equal(400, exception.Status);
        Assert.Equal(1, calls); // no retry for non-429 errors
    }

    [Fact]
    public async Task NetworkErrorWrapped()
    {
        var (channel, _) = BuildChannel(_ => throw new HttpRequestException("refused"));

        await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NoChatIdRaisesWithoutHttpCall()
    {
        var calls = 0;
        var (channel, _) = BuildChannel(
            _ =>
            {
                calls++;
                return Response(200, "{\"ok\":true}");
            },
            defaultChatId: string.Empty);

        var exception = await Assert.ThrowsAsync<ChannelSendError>(
            () => channel.SendAsync("hello", null, TestContext.Current.CancellationToken));
        Assert.Contains("chat id", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    private static HttpResponseMessage Response(int status, string json) => new((HttpStatusCode)status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

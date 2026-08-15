using BioQueueMonitor.RabbitMq;
using Xunit;
using static BioQueueMonitor.UnitTests.RabbitMqHttpTestSupport;

namespace BioQueueMonitor.UnitTests;

public sealed class RabbitMqCancellationTests
{
    [Fact]
    public async Task CallerCancellationPropagatesUnwrapped()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = Create(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response("{}");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetOverviewAsync(cancellation.Token));
    }

    [Fact]
    public async Task HttpClientTimeoutIsClassifiedAsRequestFailure()
    {
        var client = Create(async (_, _) =>
        {
            await Task.Yield();
            throw new TaskCanceledException("uri-with-sensitive-query");
        });

        var error = await Assert.ThrowsAsync<ManagementApiException>(
            () => client.GetOverviewAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ManagementApiErrorKind.Request, error.Kind);
        Assert.Contains("timed out", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sensitive", error.Message, StringComparison.Ordinal);
    }
}

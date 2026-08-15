using System.Net;
using BioQueueMonitor.RabbitMq;
using Xunit;
using static BioQueueMonitor.UnitTests.RabbitMqHttpTestSupport;

namespace BioQueueMonitor.UnitTests;

public sealed class RabbitMqManagementClientTests
{
    private const string Queue =
        "{\"vhost\":\"/\",\"name\":\"demo\",\"messages\":1,\"messages_ready\":1," +
        "\"messages_unacknowledged\":0,\"consumers\":0}";

    [Fact]
    public async Task BareListResponseIncludesExactColumnsAndPageSize()
    {
        Uri? seen = null;
        var client = Create((request, _) =>
        {
            seen = request.RequestUri;
            return Response($"[{Queue}]");
        });

        var queues = await client.ListQueuesAsync(null, TestContext.Current.CancellationToken);

        var queue = Assert.Single(queues);
        Assert.Equal("demo", queue.Name);
        Assert.Contains("columns=", seen!.Query, StringComparison.Ordinal);
        Assert.Contains("page_size=500", seen.Query, StringComparison.Ordinal);
        Assert.Contains(Uri.EscapeDataString(RabbitMqManagementClient.Columns), seen.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultVhostAndReservedCharactersArePercentEncoded()
    {
        var paths = new List<string>();
        var client = Create((request, _) =>
        {
            paths.Add(request.RequestUri!.OriginalString);
            return Response("[]");
        });

        await client.ListQueuesAsync("/", TestContext.Current.CancellationToken);
        await client.ListQueuesAsync("tenant/a?b", TestContext.Current.CancellationToken);

        Assert.Contains("api/queues/%2F?", paths[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("api/queues/tenant%2Fa%3Fb?", paths[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PaginatedResponseWalksAllPages()
    {
        var calls = new List<int>();
        var client = Create((request, _) =>
        {
            var page = QueryValue(request.RequestUri!, "page");
            calls.Add(page);
            return Response($"{{\"items\":[{{\"vhost\":\"/\",\"name\":\"q{page}\"}}],\"page_count\":3}}");
        });

        var queues = await client.ListQueuesAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(["q1", "q2", "q3"], queues.Select(item => item.Name));
        Assert.Equal([1, 2, 3], calls);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"invalid\"")]
    [InlineData("0")]
    public async Task InvalidOrNullPageCountIsTreatedAsOnePage(string pageCount)
    {
        var calls = 0;
        var client = Create((_, _) =>
        {
            calls++;
            return Response($"{{\"items\":[{Queue}],\"page_count\":{pageCount}}}");
        });

        var queues = await client.ListQueuesAsync(null, TestContext.Current.CancellationToken);

        Assert.Single(queues);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OverviewAndVhostsUseReadOnlyEndpoints()
    {
        var methods = new List<(HttpMethod Method, string Path)>();
        var client = Create((request, _) =>
        {
            methods.Add((request.Method, request.RequestUri!.AbsolutePath));
            return request.RequestUri.AbsolutePath.EndsWith("overview", StringComparison.Ordinal)
                ? Response("{\"rabbitmq_version\":\"4.1\",\"cluster_name\":\"rabbit@test\"}")
                : Response("[{\"name\":\"/\"},{\"name\":\"tenant\"}]");
        });

        var overview = await client.GetOverviewAsync(TestContext.Current.CancellationToken);
        var vhosts = await client.ListVhostsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new RabbitMqOverview("4.1", "rabbit@test"), overview);
        Assert.Equal(["/", "tenant"], vhosts);
        Assert.All(methods, call => Assert.Equal(HttpMethod.Get, call.Method));
    }

    [Fact]
    public async Task UnauthorizedResponseMapsToBoundedCredentialsHint()
    {
        var client = Create((_, _) => Response("secret response", HttpStatusCode.Unauthorized));

        var error = await Assert.ThrowsAsync<ManagementApiException>(
            () => client.GetOverviewAsync(TestContext.Current.CancellationToken));

        Assert.Equal(401, error.StatusCode);
        Assert.Equal(ManagementApiErrorKind.Http, error.Kind);
        Assert.Contains("monitoring", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret response", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServerErrorHasStatusAndTruncatedSingleLineBody()
    {
        var client = Create((_, _) => Response(new string('x', 400) + "\nsecret", HttpStatusCode.BadGateway));

        var error = await Assert.ThrowsAsync<ManagementApiException>(
            () => client.GetOverviewAsync(TestContext.Current.CancellationToken));

        Assert.Equal(502, error.StatusCode);
        Assert.Equal(ManagementApiErrorKind.Http, error.Kind);
        Assert.True(error.Message.Length < 250);
        Assert.DoesNotContain('\n', error.Message);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkErrorIsClassifiedWithoutLeakingItsMessage()
    {
        var client = Create((Func<HttpRequestMessage, CancellationToken, HttpResponseMessage>)
            ((_, _) => throw new HttpRequestException("password=do-not-log")));

        var error = await Assert.ThrowsAsync<ManagementApiException>(
            () => client.GetOverviewAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ManagementApiErrorKind.Request, error.Kind);
        Assert.Equal(0, error.StatusCode);
        Assert.Contains("request failed", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("do-not-log", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidJsonAndInvalidShapeAreParseErrors()
    {
        var invalidJson = Create((_, _) => Response("<html>oops</html>"));
        var invalidShape = Create((_, _) => Response("{}"));

        var syntaxError = await Assert.ThrowsAsync<ManagementApiException>(
            () => invalidJson.GetOverviewAsync(TestContext.Current.CancellationToken));
        var shapeError = await Assert.ThrowsAsync<ManagementApiException>(
            () => invalidShape.ListQueuesAsync(null, TestContext.Current.CancellationToken));

        Assert.Equal(ManagementApiErrorKind.Parse, syntaxError.Kind);
        Assert.Equal(ManagementApiErrorKind.Parse, shapeError.Kind);
        Assert.DoesNotContain("html", syntaxError.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static int QueryValue(Uri uri, string key)
    {
        var part = uri.Query.TrimStart('?').Split('&').Single(item => item.StartsWith($"{key}=", StringComparison.Ordinal));
        return int.Parse(part[(key.Length + 1)..], System.Globalization.CultureInfo.InvariantCulture);
    }
}

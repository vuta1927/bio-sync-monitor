using System.Net;
using System.Text;
using BioQueueMonitor.RabbitMq;

namespace BioQueueMonitor.UnitTests;

internal static class RabbitMqHttpTestSupport
{
    public static RabbitMqManagementClient Create(
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> handler) =>
        Create((request, token) => Task.FromResult(handler(request, token)));

    public static RabbitMqManagementClient Create(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        var httpClient = new HttpClient(new CallbackHandler(handler)) { BaseAddress = new Uri("http://mq.test/") };
        return new RabbitMqManagementClient(httpClient);
    }

    public static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class CallbackHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => callback(request, cancellationToken);
    }
}

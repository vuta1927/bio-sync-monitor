using System.Net.Http.Headers;
using System.Text;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.RabbitMq;
using DotNet.Testcontainers.Builders;
using Testcontainers.RabbitMq;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

[CollectionDefinition(nameof(RabbitMqLiveTestGroup))]
public sealed class RabbitMqLiveTestGroup : ICollectionFixture<RabbitMqLiveFixture>;

public sealed class RabbitMqLiveFixture : IAsyncLifetime
{
    private const string Username = "monitor";
    private const string Password = "synthetic-password";

    public RabbitMqContainer Container { get; } = new RabbitMqBuilder("rabbitmq:4.1-management-alpine")
        .WithUsername(Username)
        .WithPassword(Password)
        .WithPortBinding(15672, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
            .ForPort(15672)
            .ForPath("/api/health/checks/alarms")
            .WithBasicAuthentication(Username, Password)))
        .Build();

    public Uri ManagementUri => new(
        $"http://{Container.Hostname}:{Container.GetMappedPublicPort(15672)}/");

    public ValueTask InitializeAsync() => new(Container.StartAsync());
    public ValueTask DisposeAsync() => Container.DisposeAsync();

    public HttpClient CreateHttpClient()
    {
        var client = new HttpClient { BaseAddress = ManagementUri };
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", encoded);
        return client;
    }

    public async Task CreateQueueAsync(string queue, CancellationToken cancellationToken)
    {
        using var client = CreateHttpClient();
        using var content = new StringContent(
            "{\"durable\":false,\"auto_delete\":false,\"arguments\":{}}",
            Encoding.UTF8,
            "application/json");
        using var response = await client.PutAsync(
            $"api/queues/%2F/{Uri.EscapeDataString(queue)}",
            content,
            cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

[Collection(nameof(RabbitMqLiveTestGroup))]
public sealed class RabbitMqLiveTests(RabbitMqLiveFixture fixture)
{
    [Fact]
    public async Task OverviewParsesRealResponse()
    {
        using var httpClient = fixture.CreateHttpClient();
        var client = new RabbitMqManagementClient(httpClient);

        var overview = await client.GetOverviewAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(overview.RabbitMqVersion);
        Assert.NotEmpty(overview.ClusterName);
    }

    [Fact]
    public async Task ListQueuesParsesRealResponse()
    {
        await fixture.CreateQueueAsync("integration-orders", TestContext.Current.CancellationToken);
        using var httpClient = fixture.CreateHttpClient();
        var client = new RabbitMqManagementClient(httpClient);

        var queues = await client.ListQueuesAsync("/", TestContext.Current.CancellationToken);

        var queue = Assert.Single(queues, item => item.Name == "integration-orders");
        Assert.Equal("/", queue.Vhost);
        Assert.Equal(0, queue.Messages);
    }

    [Fact]
    public async Task HandlesDlqQueue()
    {
        await fixture.CreateQueueAsync("integration-failed.dlq", TestContext.Current.CancellationToken);
        using var httpClient = fixture.CreateHttpClient();
        var client = new RabbitMqManagementClient(httpClient);
        var queues = await client.ListQueuesAsync("/", TestContext.Current.CancellationToken);

        var selection = QueueSelector.Select(queues, new RuntimeConfig());

        Assert.Contains(selection.Selected, queue =>
            queue.Name == "integration-failed.dlq" && queue.IsDlq);
    }
}

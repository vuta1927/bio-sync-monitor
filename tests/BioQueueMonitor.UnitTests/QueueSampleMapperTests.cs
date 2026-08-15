using System.Text.Json;
using BioQueueMonitor.RabbitMq;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class QueueSampleMapperTests
{
    [Fact]
    public void MapsFullPayload()
    {
        var sample = Map("""
            {"vhost":"/etc","name":"etc.orders","messages":12,"messages_ready":10,
             "messages_unacknowledged":2,"consumers":3,"message_stats":{"publish":1500,
             "publish_details":{"rate":5.5},"deliver_get_details":{"rate":5.4},
             "ack_details":{"rate":5.3}}}
            """);

        Assert.Equal(("/etc", "etc.orders"), (sample.Vhost, sample.Name));
        Assert.Equal((12L, 10L, 2L, 3),
            (sample.Messages, sample.MessagesReady, sample.MessagesUnacked, sample.Consumers));
        Assert.Equal((5.5, 5.4, 5.3), (sample.PublishRate, sample.DeliverRate, sample.AckRate));
        Assert.Equal(1500, sample.PublishTotal);
    }

    [Fact]
    public void MissingMessageStatsMapsToNoPublishTotalAndZeroRates()
    {
        var sample = Map("""{"vhost":"/","name":"quiet","messages":0,"consumers":1}""");

        Assert.Null(sample.PublishTotal);
        Assert.Equal((0D, 0D, 0D), (sample.PublishRate, sample.DeliverRate, sample.AckRate));
    }

    [Fact]
    public void PartialMessageStatsUsesAvailableValues()
    {
        var sample = Map("""{"vhost":"/","name":"partial","message_stats":{"publish":7}}""");

        Assert.Equal(7, sample.PublishTotal);
        Assert.Equal(0, sample.PublishRate);
    }

    [Fact]
    public void MissingCountsDefaultToZero()
    {
        var sample = Map("""{"vhost":"/","name":"sparse"}""");

        Assert.Equal((0L, 0L, 0L, 0),
            (sample.Messages, sample.MessagesReady, sample.MessagesUnacked, sample.Consumers));
    }

    [Fact]
    public void ExplicitNullsDoNotThrow()
    {
        var sample = Map("""
            {"vhost":"/","name":"down-node","messages":null,"messages_ready":null,
             "messages_unacknowledged":null,"consumers":null,
             "message_stats":{"publish":null,"publish_details":{"rate":null}}}
            """);

        Assert.Equal((0L, 0L, 0L, 0),
            (sample.Messages, sample.MessagesReady, sample.MessagesUnacked, sample.Consumers));
        Assert.Null(sample.PublishTotal);
        Assert.Equal(0, sample.PublishRate);
    }

    [Fact]
    public void NumericStringsBooleansAndFractionalNumbersFollowPythonConversions()
    {
        var sample = Map("""
            {"messages":"12","messages_ready":true,"messages_unacknowledged":4.9,
             "consumers":false,"message_stats":{"publish":"18","ack_details":{"rate":"2.25"}}}
            """);

        Assert.Equal((12L, 1L, 4L, 0),
            (sample.Messages, sample.MessagesReady, sample.MessagesUnacked, sample.Consumers));
        Assert.Equal(18, sample.PublishTotal);
        Assert.Equal(2.25, sample.AckRate);
    }

    [Fact]
    public void MalformedValuesUseSafeDefaults()
    {
        var sample = Map("""
            {"vhost":null,"name":[],"messages":"nope","consumers":9223372036854775807,
             "message_stats":[],"messages_ready":{}}
            """);

        Assert.Equal(string.Empty, sample.Vhost);
        Assert.Equal(string.Empty, sample.Name);
        Assert.Equal(0, sample.Messages);
        Assert.Equal(0, sample.Consumers);
        Assert.Null(sample.PublishTotal);
    }

    private static QueueSample Map(string json)
    {
        using var document = JsonDocument.Parse(json);
        return QueueSampleMapper.FromApi(document.RootElement);
    }
}

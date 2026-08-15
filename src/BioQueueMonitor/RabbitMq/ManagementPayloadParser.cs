using System.Globalization;
using System.Text.Json;

namespace BioQueueMonitor.RabbitMq;

internal static class ManagementPayloadParser
{
    public static RabbitMqOverview ParseOverview(JsonElement root)
    {
        RequireObject(root, "overview");
        return new RabbitMqOverview(Text(root, "rabbitmq_version"), Text(root, "cluster_name"));
    }

    public static IReadOnlyList<string> ParseVhosts(JsonElement root)
    {
        RequireArray(root, "vhosts");
        var vhosts = new List<string>();
        foreach (var item in root.EnumerateArray())
        {
            RequireObject(item, "vhost");
            vhosts.Add(Text(item, "name"));
        }
        return vhosts;
    }

    public static QueuePage ParseQueuePage(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return new QueuePage(MapQueues(root), 1, true);
        RequireObject(root, "queue page");
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw ParseError("queue page does not contain an items array");
        var pageCount = root.TryGetProperty("page_count", out var count) ? PositiveInt(count) : 1;
        return new QueuePage(MapQueues(items), pageCount, false);
    }

    private static List<QueueSample> MapQueues(JsonElement items)
    {
        var queues = new List<QueueSample>();
        foreach (var item in items.EnumerateArray())
        {
            RequireObject(item, "queue");
            queues.Add(QueueSampleMapper.FromApi(item));
        }
        return queues;
    }

    private static int PositiveInt(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return 1;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0)
            return number;
        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) && number > 0)
        {
            return number;
        }
        return 1;
    }

    private static string Text(JsonElement source, string property) =>
        source.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static void RequireArray(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Array) throw ParseError($"{name} payload must be an array");
    }

    private static void RequireObject(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object) throw ParseError($"{name} payload must be an object");
    }

    private static ManagementApiException ParseError(string message) =>
        new(ManagementApiErrorKind.Parse, 0, message);
}

internal sealed record QueuePage(IReadOnlyList<QueueSample> Items, int PageCount, bool IsBareList);

using System.Globalization;
using System.Text.Json;

namespace BioQueueMonitor.RabbitMq;

internal static class QueueSampleMapper
{
    public static QueueSample FromApi(JsonElement raw)
    {
        var stats = ObjectProperty(raw, "message_stats");
        var publish = stats is { } value && value.TryGetProperty("publish", out var total)
            ? AsNullableInt64(total)
            : null;

        return new QueueSample(
            StringProperty(raw, "vhost"),
            StringProperty(raw, "name"),
            Int64Property(raw, "messages"),
            Int64Property(raw, "messages_ready"),
            Int64Property(raw, "messages_unacknowledged"),
            Int32Property(raw, "consumers"),
            Rate(stats, "publish_details"),
            Rate(stats, "deliver_get_details"),
            Rate(stats, "ack_details"),
            publish);
    }

    internal static long AsInt64(JsonElement value, long fallback = 0)
    {
        if (value.ValueKind == JsonValueKind.True) return 1;
        if (value.ValueKind == JsonValueKind.False) return 0;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var integer)) return integer;
            if (value.TryGetDouble(out var number) && double.IsFinite(number) &&
                number >= -9_223_372_036_854_775_808D && number < 9_223_372_036_854_775_808D)
            {
                return (long)Math.Truncate(number);
            }
        }
        if (value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static long? AsNullableInt64(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null ? null : AsInt64(value);

    private static double AsDouble(JsonElement value, double fallback = 0)
    {
        if (value.ValueKind == JsonValueKind.True) return 1;
        if (value.ValueKind == JsonValueKind.False) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static double Rate(JsonElement? stats, string key)
    {
        var detail = stats is { } value ? ObjectProperty(value, key) : null;
        return detail is { } item && item.TryGetProperty("rate", out var rate) ? AsDouble(rate) : 0;
    }

    private static JsonElement? ObjectProperty(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string StringProperty(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long Int64Property(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) ? AsInt64(value) : 0;

    private static int Int32Property(JsonElement source, string name)
    {
        var value = Int64Property(source, name);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : 0;
    }
}

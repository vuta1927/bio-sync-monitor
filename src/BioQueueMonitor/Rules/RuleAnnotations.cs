using System.Collections.Immutable;

namespace BioQueueMonitor.Rules;

internal static class RuleAnnotations
{
    public static ImmutableDictionary<string, string> Labels(
        string rule,
        string vhost,
        string queue) =>
        ImmutableDictionary<string, string>.Empty
            .Add("vhost", vhost)
            .Add("queue", queue)
            .Add("rule", rule);

    public static ImmutableDictionary<string, object?> Values(
        params (string Name, object? Value)[] values)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            builder[name] = value;
        }

        return builder.ToImmutable();
    }
}

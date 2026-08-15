using System.Collections.Immutable;
using BioQueueMonitor.Alerts;
using BioQueueMonitor.Alerts.Channels;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.UnitTests;

/// <summary>Records every send; can be told to fail its first N attempts, then succeed.</summary>
internal sealed class FakeAlertChannel(string name = "telegram", int failTimes = 0) : IAlertChannel
{
    private int remainingFailures = failTimes;

    public string Name => name;

    public List<string> SentTexts { get; } = [];

    public List<string?> Targets { get; } = [];

    public Task SendAsync(string text, string? targetOverride, CancellationToken cancellationToken)
    {
        Targets.Add(targetOverride);
        if (remainingFailures > 0)
        {
            remainingFailures--;
            throw new ChannelSendError(500, "transient");
        }

        SentTexts.Add(text);
        return Task.CompletedTask;
    }
}

internal sealed record NotificationAuditRow(
    DateTimeOffset Ts,
    string Channel,
    string Kind,
    IReadOnlyCollection<long> AlertIds,
    string Status,
    string? Error,
    string Preview);

internal sealed class FakeNotificationAudit : INotificationAudit
{
    public List<NotificationAuditRow> Rows { get; } = [];

    public Task InsertAsync(
        DateTimeOffset ts,
        string channel,
        string kind,
        IReadOnlyCollection<long> alertIds,
        string status,
        string? error,
        string preview,
        CancellationToken cancellationToken)
    {
        Rows.Add(new NotificationAuditRow(ts, channel, kind, alertIds, status, error, preview));
        return Task.CompletedTask;
    }
}

/// <summary>In-memory <see cref="IAlertPersistence"/> keyed by alert id, mirrors the Python
/// suite's <c>FakeAlertRepo</c> (a plain dict test double, not a real repository).</summary>
internal sealed class FakeAlertPersistence : IAlertPersistence
{
    private long nextId = 1000;

    public Dictionary<long, AlertRow> Rows { get; } = [];

    public Task<IReadOnlyDictionary<string, AlertRow>> LoadActiveAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, AlertRow>>(
            Rows.Values.Where(row => row.State != "resolved").ToDictionary(row => row.DedupKey, StringComparer.Ordinal));

    public Task<long> InsertAsync(AlertRow row, CancellationToken cancellationToken)
    {
        var id = nextId++;
        Rows[id] = row with { Id = id };
        return Task.FromResult(id);
    }

    public Task UpdateAsync(AlertRow row, CancellationToken cancellationToken)
    {
        if (row.Id is { } id)
        {
            Rows[id] = row;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(long alertId, CancellationToken cancellationToken)
    {
        Rows.Remove(alertId);
        return Task.CompletedTask;
    }

    public Task TouchNotifiedAsync(
        IReadOnlyCollection<long> alertIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var id in alertIds)
        {
            if (Rows.TryGetValue(id, out var row))
            {
                Rows[id] = row with { LastNotifiedAt = now, NotifyCount = row.NotifyCount + 1 };
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AlertRow>> FiringUnnotifiedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AlertRow>>(
            [.. Rows.Values.Where(row => row.State == "firing" && row.LastNotifiedAt is null)]);
}

/// <summary>Config snapshot that can be swapped mid-test to prove live re-read (no stale construction values).</summary>
internal sealed class MutableConfigProvider(RuntimeConfig runtime) : IConfigSnapshotProvider
{
    private EffectiveConfig current = new(runtime, 1, "test");

    public EffectiveConfig Get() => current;

    public void Set(RuntimeConfig runtimeConfig) => current = current with { Runtime = runtimeConfig, Version = current.Version + 1 };

    public Task<EffectiveConfig> ReloadAsync(CancellationToken cancellationToken) => Task.FromResult(current);
}

internal static class AlertsTestFactory
{
    public static AlertRow MakeAlertRow(long id, string rule = "no_consumer_backlog") => new(
        id,
        $"{rule}:/:q{id}",
        rule,
        "/",
        $"q{id}",
        "firing",
        "warning",
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        null,
        null,
        0,
        0,
        "{}",
        "{}");

    public static Notification MakeNotification(
        long id, NotificationKind kind = NotificationKind.Firing, string rule = "no_consumer_backlog") =>
        new(kind, MakeAlertRow(id, rule) with { State = kind == NotificationKind.Resolved ? "resolved" : "firing" });
}

using System.Collections.Immutable;
using BioQueueMonitor.Alerts;
using BioQueueMonitor.Data.Repositories;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>
/// MessageFormatter: grouping, HTML escaping, 4096-char split.
/// Ported 1:1 from tests/test_message_formatter.py.
/// </summary>
public sealed class MessageFormatterTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 14, 3, 49, 0, TimeSpan.Zero); // 10:49 +07

    [Fact]
    public void FiringBatchGroupsByRuleAndMatchesHeaderShape()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(
                queue: "etc.transaction.sync",
                annotations: new Dictionary<string, object?> { ["messages_ready"] = 847, ["consumers"] = 0 })),
            new Notification(NotificationKind.Firing, AlertRow(
                queue: "etc.container-gate.sync",
                annotations: new Dictionary<string, object?> { ["messages_ready"] = 213, ["consumers"] = 0 })),
        };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        var text = Assert.Single(texts);
        Assert.Contains("🚨", text, StringComparison.Ordinal);
        Assert.Contains("2 cảnh báo", text, StringComparison.Ordinal);
        Assert.Contains("10:49 14/08", text, StringComparison.Ordinal);
        Assert.Contains("Không có consumer", text, StringComparison.Ordinal);
        Assert.Contains("etc.transaction.sync", text, StringComparison.Ordinal);
        Assert.Contains("847 msg chờ", text, StringComparison.Ordinal);
        Assert.Contains("Nhắc lại sau 4h", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvedBatchUsesCheckEmojiAndNoRepeatFooter()
    {
        var notes = new[] { new Notification(NotificationKind.Resolved, AlertRow(state: "resolved")) };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        Assert.Contains("✅", texts[0], StringComparison.Ordinal);
        Assert.Contains("đã xử lý", texts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Nhắc lại", texts[0], StringComparison.Ordinal);
    }

    [Fact]
    public void FiringAndResolvedRenderAsSeparateBlocks()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(queue: "a")),
            new Notification(NotificationKind.Resolved, AlertRow(queue: "b", state: "resolved")),
        };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        var text = Assert.Single(texts);
        Assert.Contains("🚨", text, StringComparison.Ordinal);
        Assert.Contains("✅", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatNotificationMarkedDistinctly()
    {
        var notes = new[] { new Notification(NotificationKind.Repeat, AlertRow()) };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        Assert.Contains("(nhắc lại)", texts[0], StringComparison.Ordinal);
    }

    [Fact]
    public void DlqGrowthLineShowsDeltaAndTotal()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(
                rule: "dlq_growth",
                queue: "orders.dlq",
                annotations: new Dictionary<string, object?> { ["total_messages"] = 14 },
                eventTotal: 3)),
        };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        Assert.Contains("+3 msg (tổng 14)", texts[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ScrapeFailedLineShowsConsecutiveAndError()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(
                rule: "monitor_scrape_failed",
                queue: "cluster",
                annotations: new Dictionary<string, object?>
                {
                    ["consecutive"] = 5,
                    ["last_error"] = "ConnectError: refused",
                })),
        };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        Assert.Contains("5 lần lỗi liên tiếp", texts[0], StringComparison.Ordinal);
        Assert.Contains("ConnectError", texts[0], StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlSpecialCharsEscaped()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(queue: "orders<script>alert(1)</script>")),
        };
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        Assert.DoesNotContain("<script>", texts[0], StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", texts[0], StringComparison.Ordinal);
    }

    [Fact]
    public void LongBatchSplitsAt4096Chars()
    {
        var notes = Enumerable.Range(0, 300)
            .Select(i => new Notification(NotificationKind.Firing, AlertRow(
                queue: $"queue-{i}",
                annotations: new Dictionary<string, object?> { ["messages_ready"] = i, ["consumers"] = 0 })))
            .ToArray();
        var texts = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240);
        Assert.True(texts.Length > 1);
        Assert.All(texts, text => Assert.True(text.Length <= MessageFormatter.TelegramMaxChars));
    }

    [Fact]
    public void GroupingOrderIsStableAcrossCalls()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(
                rule: "dlq_growth", queue: "d1",
                annotations: new Dictionary<string, object?> { ["total_messages"] = 1 })),
            new Notification(NotificationKind.Firing, AlertRow(
                queue: "q1",
                annotations: new Dictionary<string, object?> { ["messages_ready"] = 1, ["consumers"] = 0 })),
            new Notification(NotificationKind.Firing, AlertRow(
                rule: "dlq_growth", queue: "d2",
                annotations: new Dictionary<string, object?> { ["total_messages"] = 2 })),
        };
        var text1 = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240)[0];
        var text2 = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240)[0];
        Assert.Equal(text1, text2);
    }

    [Fact]
    public void EmptyNotificationsRendersNoBlocks() =>
        Assert.Equal([string.Empty], MessageFormatter.Render([], Now, repeatIntervalMinutes: 240));

    [Fact]
    public void RepeatIntervalUnderAnHourShownInMinutes()
    {
        var notes = new[] { new Notification(NotificationKind.Firing, AlertRow()) };
        var text = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 1)[0];
        Assert.Contains("Nhắc lại sau 1 phút", text, StringComparison.Ordinal);
        Assert.DoesNotContain("0.0166667h", text, StringComparison.Ordinal); // regression: raw hours produced ugly float
    }

    [Fact]
    public void RepeatIntervalHoursStillShownCleanly()
    {
        var notes = new[] { new Notification(NotificationKind.Firing, AlertRow()) };
        var text = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240)[0];
        Assert.Contains("Nhắc lại sau 4h", text, StringComparison.Ordinal);
    }

    [Fact]
    public void VhostDisambiguatesSameNamedQueueAcrossVhosts()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(vhost: "/etc", queue: "orders")),
            new Notification(NotificationKind.Firing, AlertRow(vhost: "/billing", queue: "orders")),
        };
        var text = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240)[0];
        Assert.Contains("/etc orders", text, StringComparison.Ordinal);
        Assert.Contains("/billing orders", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ClusterScopedAlertHasNoStrayVhostPrefix()
    {
        var notes = new[]
        {
            new Notification(NotificationKind.Firing, AlertRow(
                rule: "monitor_scrape_failed",
                vhost: "cluster",
                queue: "cluster",
                annotations: new Dictionary<string, object?> { ["consecutive"] = 3, ["last_error"] = "timeout" })),
        };
        var text = MessageFormatter.Render(notes, Now, repeatIntervalMinutes: 240)[0];
        Assert.Contains("• RabbitMQ — 3 lần lỗi liên tiếp: timeout", text, StringComparison.Ordinal);
    }

    private static AlertRow AlertRow(
        string rule = "no_consumer_backlog",
        string queue = "demo",
        string state = "firing",
        string vhost = "/",
        IReadOnlyDictionary<string, object?>? annotations = null,
        long eventTotal = 0,
        DateTimeOffset? firstSeen = null,
        DateTimeOffset? startedAt = null) =>
        new(
            1,
            $"{rule}:{vhost}:{queue}",
            rule,
            vhost,
            queue,
            state,
            "warning",
            firstSeen ?? Now,
            startedAt ?? Now,
            Now,
            null,
            null,
            0,
            eventTotal,
            "{}",
            AlertAnnotationCodec.SerializeAnnotations(
                (annotations ?? new Dictionary<string, object?>()).ToImmutableDictionary(StringComparer.Ordinal)));
}

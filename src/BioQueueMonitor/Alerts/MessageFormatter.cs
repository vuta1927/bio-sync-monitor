using System.Collections.Immutable;
using System.Globalization;
using BioQueueMonitor.Data.Repositories;

namespace BioQueueMonitor.Alerts;

/// <summary>
/// Batch of <see cref="Notification"/> -&gt; Telegram-ready text.
///
/// Grouped by kind (firing/repeat together, resolved separate) then by rule,
/// HTML-escaped, split at Telegram's 4096-char limit. Wording matches the
/// Telegram preview panel on the approved dashboard mockup's Alerts screen.
/// Vietnamese strings are copied verbatim from the Python source — do not
/// translate or rephrase.
/// </summary>
internal static class MessageFormatter
{
    public const int TelegramMaxChars = 4096;

    private static readonly Dictionary<string, string> RuleLabels =
        new(StringComparer.Ordinal)
        {
            ["no_consumer_backlog"] = "Không có consumer",
            ["high_backlog"] = "Backlog lớn",
            ["dlq_growth"] = "DLQ nhận message mới",
            ["monitor_scrape_failed"] = "Poll RabbitMQ thất bại",
        };

    /// <summary>One or more text blocks (already split at 4096 chars), ready to send as-is.</summary>
    public static ImmutableArray<string> Render(
        IReadOnlyList<Notification> notifications,
        DateTimeOffset now,
        int repeatIntervalMinutes,
        string displayTimeZoneId = "Asia/Ho_Chi_Minh")
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(displayTimeZoneId);
        var localNow = TimeZoneInfo.ConvertTime(now, timeZone);
        var headerTime = localNow.ToString("HH:mm dd/MM", CultureInfo.InvariantCulture);

        var firingLike = notifications
            .Where(n => n.Kind is NotificationKind.Firing or NotificationKind.Repeat)
            .ToList();
        var resolved = notifications.Where(n => n.Kind == NotificationKind.Resolved).ToList();

        var blocks = new List<string>();
        if (firingLike.Count > 0)
        {
            blocks.Add(RenderGroup("🚨", "cảnh báo", firingLike, headerTime, repeatIntervalMinutes));
        }

        if (resolved.Count > 0)
        {
            blocks.Add(RenderGroup("✅", "đã xử lý", resolved, headerTime, null));
        }

        return Split(string.Join("\n\n", blocks));
    }

    private static string RenderGroup(
        string emoji,
        string label,
        List<Notification> items,
        string headerTime,
        int? repeatIntervalMinutes)
    {
        var header = $"{emoji} [bio-queue-monitor] {items.Count} {label} — {headerTime}";

        var ruleOrder = new List<string>();
        var byRule = new Dictionary<string, List<Notification>>(StringComparer.Ordinal);
        foreach (var notification in items)
        {
            var rule = notification.Alert.Rule;
            if (!byRule.TryGetValue(rule, out var group))
            {
                group = [];
                byRule[rule] = group;
                ruleOrder.Add(rule);
            }

            group.Add(notification);
        }

        var sections = ruleOrder.Select(rule =>
        {
            var group = byRule[rule];
            var ruleLabel = RuleLabels.TryGetValue(rule, out var mapped) ? mapped : rule;
            var lines = string.Join(
                "\n", group.Select(n => LineFor(n.Alert, n.Kind == NotificationKind.Repeat)));
            return $"[{ruleLabel}] ({group.Count})\n{lines}";
        });
        var body = string.Join("\n\n", sections);

        var footer = repeatIntervalMinutes is { } minutes && minutes != 0
            ? $"\n\nNhắc lại sau {FormatDuration(minutes)} nếu chưa xử lý."
            : string.Empty;
        return $"{header}\n\n{body}{footer}";
    }

    private static string FormatDuration(int minutes)
    {
        if (minutes < 60)
        {
            return $"{minutes} phút";
        }

        var hours = minutes / 60.0;
        return $"{hours.ToString("G", CultureInfo.InvariantCulture)}h";
    }

    private static string LineFor(AlertRow alert, bool isRepeat)
    {
        var annotations = AlertAnnotationCodec.ParseAnnotations(alert.AnnotationsJson);
        var queue = EscapeHtml(alert.Queue ?? string.Empty);
        // vhost prefix disambiguates same-named queues across vhosts (e.g. /etc,
        // /billing, /ops all monitored in the target deployment)
        var vhost = EscapeHtml(alert.Vhost ?? string.Empty);
        var label = !string.IsNullOrEmpty(vhost) && vhost != "cluster" ? $"{vhost} {queue}" : queue;

        var line = alert.Rule switch
        {
            "no_consumer_backlog" or "high_backlog" => BacklogLine(alert, label, annotations),
            "dlq_growth" => DlqLine(alert, label, annotations),
            "monitor_scrape_failed" => ScrapeFailedLine(annotations),
            _ => $"• {label}",
        };

        return isRepeat ? $"{line} (nhắc lại)" : line;
    }

    private static string BacklogLine(
        AlertRow alert, string label, ImmutableDictionary<string, System.Text.Json.JsonElement> annotations)
    {
        var ready = AnnotationsReader.NumberOrPlaceholder(annotations, "messages_ready");
        var consumers = AnnotationsReader.NumberOrDefault(annotations, "consumers", 0);
        var started = alert.StartedAt ?? alert.FirstSeen;
        var totalSeconds = (alert.LastSeen - started).TotalSeconds;
        var minutes = Math.Max(0, (long)Math.Floor(totalSeconds / 60));
        return $"• {label} — {ready} msg chờ, {consumers} consumer, {minutes} phút";
    }

    private static string DlqLine(
        AlertRow alert, string label, ImmutableDictionary<string, System.Text.Json.JsonElement> annotations)
    {
        var total = AnnotationsReader.NumberOrPlaceholder(annotations, "total_messages");
        return $"• {label} — +{alert.EventTotal} msg (tổng {total})";
    }

    private static string ScrapeFailedLine(
        ImmutableDictionary<string, System.Text.Json.JsonElement> annotations)
    {
        var consecutive = AnnotationsReader.NumberOrPlaceholder(annotations, "consecutive");
        var lastError = EscapeHtml(AnnotationsReader.StringOrDefault(annotations, "last_error", string.Empty));
        var truncated = lastError.Length > 120 ? lastError[..120] : lastError;
        return $"• RabbitMQ — {consecutive} lần lỗi liên tiếp: {truncated}";
    }

    private static string EscapeHtml(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static ImmutableArray<string> Split(string text)
    {
        if (text.Length <= TelegramMaxChars)
        {
            return [text];
        }

        var chunks = ImmutableArray.CreateBuilder<string>();
        var current = new List<string>();
        var currentLength = 0;
        foreach (var line in text.Split('\n'))
        {
            var addLength = line.Length + 1;
            if (current.Count > 0 && currentLength + addLength > TelegramMaxChars)
            {
                chunks.Add(string.Join("\n", current));
                current.Clear();
                currentLength = 0;
            }

            current.Add(line);
            currentLength += addLength;
        }

        if (current.Count > 0)
        {
            chunks.Add(string.Join("\n", current));
        }

        return chunks.ToImmutable();
    }
}

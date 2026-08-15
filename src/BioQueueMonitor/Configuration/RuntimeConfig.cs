using System.Collections.Immutable;

namespace BioQueueMonitor.Configuration;

internal sealed record RuntimeConfig
{
    public ImmutableArray<string> Vhosts { get; init; } = [];
    public int PollIntervalSeconds { get; init; } = 30;
    public bool AutoDiscover { get; init; } = true;
    public ImmutableArray<string> IncludePatterns { get; init; } = ["*"];
    public ImmutableArray<string> ExcludePatterns { get; init; } = ["amq.*"];
    public ImmutableArray<string> DlqPatterns { get; init; } = ["*.dlq", "*-dlq", "*.dead-letter"];
    public bool RuleNoConsumerEnabled { get; init; } = true;
    public int RuleNoConsumerMinReady { get; init; } = 1;
    public int RuleNoConsumerForMinutes { get; init; } = 10;
    public bool RuleDlqEnabled { get; init; } = true;
    public int RuleDlqMinDelta { get; init; } = 1;
    public bool RuleScrapeFailEnabled { get; init; } = true;
    public int RuleScrapeFailAfter { get; init; } = 3;
    public bool RuleHighBacklogEnabled { get; init; }
    public int RuleHighBacklogThreshold { get; init; } = 5000;
    public int RuleHighBacklogForMinutes { get; init; } = 10;
    public int AlertBatchWindowSeconds { get; init; } = 60;
    public int AlertRepeatIntervalMinutes { get; init; } = 240;
    public int AlertResolveGraceCycles { get; init; } = 1;
    public bool AlertSendResolved { get; init; } = true;
    public int DlqResolveAfterMinutes { get; init; } = 60;
    public bool TelegramEnabled { get; init; }
    public string TelegramChatId { get; init; } = string.Empty;
    public bool SmtpEnabled { get; init; }
    public string SmtpHost { get; init; } = string.Empty;
    public int SmtpPort { get; init; } = 587;
    public string SmtpFrom { get; init; } = string.Empty;
    public ImmutableArray<string> SmtpRecipients { get; init; } = [];

    public static RuntimeConfig FromSettings(SettingsOptions settings) => new()
    {
        Vhosts = [.. settings.VhostList],
        PollIntervalSeconds = settings.PollIntervalSeconds,
        IncludePatterns = [.. settings.IncludePatterns],
        ExcludePatterns = [.. settings.ExcludePatterns],
        DlqPatterns = [.. settings.DlqPatternList],
        RuleNoConsumerEnabled = settings.RuleNoConsumerEnabled,
        RuleNoConsumerMinReady = settings.RuleNoConsumerMinReady,
        RuleNoConsumerForMinutes = settings.RuleNoConsumerForMinutes,
        RuleDlqEnabled = settings.RuleDlqEnabled,
        RuleScrapeFailAfter = settings.ScrapeFailAlertAfter,
        AlertBatchWindowSeconds = settings.AlertBatchWindowSeconds,
        AlertRepeatIntervalMinutes = settings.AlertRepeatIntervalMinutes,
        AlertResolveGraceCycles = settings.AlertResolveGraceCycles,
        AlertSendResolved = settings.AlertSendResolved,
        TelegramEnabled = settings.TelegramEnabled,
        TelegramChatId = settings.TelegramChatId,
        SmtpEnabled = settings.SmtpEnabled,
        SmtpHost = settings.SmtpHost,
        SmtpPort = settings.SmtpPort,
        SmtpFrom = settings.SmtpFrom,
        SmtpRecipients = [.. settings.SmtpRecipients],
    };

    public bool IsValid(out IReadOnlyDictionary<string, string> errors)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        Minimum(found, PollIntervalSeconds, 10, "poll_interval_seconds");
        Minimum(found, RuleNoConsumerMinReady, 1, "rule_no_consumer_min_ready");
        Minimum(found, RuleNoConsumerForMinutes, 1, "rule_no_consumer_for_minutes");
        Minimum(found, RuleDlqMinDelta, 1, "rule_dlq_min_delta");
        Minimum(found, RuleScrapeFailAfter, 1, "rule_scrape_fail_after");
        Minimum(found, RuleHighBacklogThreshold, 1, "rule_high_backlog_threshold");
        Minimum(found, RuleHighBacklogForMinutes, 1, "rule_high_backlog_for_minutes");
        Minimum(found, AlertBatchWindowSeconds, 1, "alert_batch_window_seconds");
        Minimum(found, AlertRepeatIntervalMinutes, 1, "alert_repeat_interval_minutes");
        Minimum(found, AlertResolveGraceCycles, 0, "alert_resolve_grace_cycles");
        Minimum(found, DlqResolveAfterMinutes, 1, "dlq_resolve_after_minutes");
        Strings(found, Vhosts, "vhosts");
        Strings(found, IncludePatterns, "include_patterns", requireItem: true);
        Strings(found, ExcludePatterns, "exclude_patterns");
        Strings(found, DlqPatterns, "dlq_patterns");
        Strings(found, SmtpRecipients, "smtp_recipients");
        NotNull(found, TelegramChatId, "telegram_chat_id");
        NotNull(found, SmtpHost, "smtp_host");
        NotNull(found, SmtpFrom, "smtp_from");
        errors = found;
        return found.Count == 0;
    }

    private static void Minimum(Dictionary<string, string> errors, int value, int minimum, string key)
    {
        if (value < minimum) errors[key] = $"must be at least {minimum}";
    }

    private static void Strings(
        Dictionary<string, string> errors,
        ImmutableArray<string> values,
        string key,
        bool requireItem = false)
    {
        if (values.IsDefault || (requireItem && values.IsEmpty))
        {
            errors[key] = requireItem ? "must contain at least one pattern" : "must be an array";
        }
        else if (values.Any(value => value is null))
        {
            errors[key] = "must contain only strings";
        }
    }

    private static void NotNull(Dictionary<string, string> errors, string value, string key)
    {
        if (value is null) errors[key] = "must be a string";
    }
}

internal sealed record EffectiveConfig(RuntimeConfig Runtime, int Version, string Source);

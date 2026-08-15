using System.Globalization;

namespace BioQueueMonitor.Configuration;

internal sealed class SettingsOptions
{
    private readonly List<string> loadErrors = [];
    public string AppEnvironment { get; private set; } = "dev";
    public string LogLevel { get; private set; } = "INFO";
    public int HttpPort { get; private set; } = 8080;
    public string DisplayTimezone { get; private set; } = "Asia/Ho_Chi_Minh";
    public string DatabaseUrl { get; private set; } = string.Empty;
    public string RabbitMqManagementUrl { get; private set; } = string.Empty;
    public string RabbitMqUser { get; private set; } = "guest";
    public string RabbitMqPassword { get; private set; } = string.Empty;
    public string RabbitMqVhosts { get; private set; } = string.Empty;
    public bool RabbitMqVerifyTls { get; private set; } = true;
    public int PollIntervalSeconds { get; private set; } = 30;
    public int PollTimeoutSeconds { get; private set; } = 10;
    public string QueueIncludePatterns { get; private set; } = "*";
    public string QueueExcludePatterns { get; private set; } = "amq.*";
    public string DlqPatterns { get; private set; } = "*.dlq,*-dlq,*.dead-letter";
    public bool RuleNoConsumerEnabled { get; private set; } = true;
    public int RuleNoConsumerForMinutes { get; private set; } = 10;
    public int RuleNoConsumerMinReady { get; private set; } = 1;
    public bool RuleDlqEnabled { get; private set; } = true;
    public int ScrapeFailAlertAfter { get; private set; } = 3;
    public int AlertBatchWindowSeconds { get; private set; } = 60;
    public int AlertRepeatIntervalMinutes { get; private set; } = 240;
    public int AlertResolveGraceCycles { get; private set; } = 1;
    public bool AlertSendResolved { get; private set; } = true;
    public bool TelegramEnabled { get; private set; }
    public string TelegramBotToken { get; private set; } = string.Empty;
    public string TelegramChatId { get; private set; } = string.Empty;
    public int TelegramMaxMessagesPerMinute { get; private set; } = 18;
    public bool SmtpEnabled { get; private set; }
    public string SmtpHost { get; private set; } = string.Empty;
    public int SmtpPort { get; private set; } = 587;
    public string SmtpUser { get; private set; } = string.Empty;
    public string SmtpPassword { get; private set; } = string.Empty;
    public string SmtpFrom { get; private set; } = string.Empty;
    public string SmtpTo { get; private set; } = string.Empty;
    public bool SmtpStartTls { get; private set; } = true;
    public bool DashboardAuthEnabled { get; private set; } = true;
    public string DashboardUser { get; private set; } = "admin";
    public string DashboardPassword { get; private set; } = string.Empty;
    public int SnapshotRetentionDays { get; private set; } = 30;
    public int EventRetentionDays { get; private set; } = 180;

    public IReadOnlyList<string> VhostList => Csv(RabbitMqVhosts);
    public IReadOnlyList<string> IncludePatterns => Csv(QueueIncludePatterns);
    public IReadOnlyList<string> ExcludePatterns => Csv(QueueExcludePatterns);
    public IReadOnlyList<string> DlqPatternList => Csv(DlqPatterns);
    public IReadOnlyList<string> SmtpRecipients => Csv(SmtpTo);

    public void Load(IConfiguration configuration)
    {
        loadErrors.Clear();
        AppEnvironment = Text(configuration, "APP_ENV", AppEnvironment);
        LogLevel = Text(configuration, "LOG_LEVEL", LogLevel);
        HttpPort = Integer(configuration, "HTTP_PORT", HttpPort);
        DisplayTimezone = Text(configuration, "DISPLAY_TIMEZONE", DisplayTimezone);
        DatabaseUrl = Text(configuration, "DATABASE_URL", DatabaseUrl);
        RabbitMqManagementUrl = Text(configuration, "RABBITMQ_MGMT_URL", RabbitMqManagementUrl).TrimEnd('/');
        RabbitMqUser = Text(configuration, "RABBITMQ_USER", RabbitMqUser);
        RabbitMqPassword = Text(configuration, "RABBITMQ_PASSWORD", RabbitMqPassword);
        RabbitMqVhosts = Text(configuration, "RABBITMQ_VHOSTS", RabbitMqVhosts);
        RabbitMqVerifyTls = Boolean(configuration, "RABBITMQ_VERIFY_TLS", RabbitMqVerifyTls);
        PollIntervalSeconds = Integer(configuration, "POLL_INTERVAL_SECONDS", PollIntervalSeconds);
        PollTimeoutSeconds = Integer(configuration, "POLL_TIMEOUT_SECONDS", PollTimeoutSeconds);
        QueueIncludePatterns = Text(configuration, "QUEUE_INCLUDE_PATTERNS", QueueIncludePatterns);
        QueueExcludePatterns = Text(configuration, "QUEUE_EXCLUDE_PATTERNS", QueueExcludePatterns);
        DlqPatterns = Text(configuration, "DLQ_PATTERNS", DlqPatterns);
        RuleNoConsumerEnabled = Boolean(configuration, "RULE_NO_CONSUMER_ENABLED", RuleNoConsumerEnabled);
        RuleNoConsumerForMinutes = Integer(configuration, "RULE_NO_CONSUMER_FOR_MINUTES", RuleNoConsumerForMinutes);
        RuleNoConsumerMinReady = Integer(configuration, "RULE_NO_CONSUMER_MIN_READY", RuleNoConsumerMinReady);
        RuleDlqEnabled = Boolean(configuration, "RULE_DLQ_ENABLED", RuleDlqEnabled);
        ScrapeFailAlertAfter = Integer(configuration, "SCRAPE_FAIL_ALERT_AFTER", ScrapeFailAlertAfter);
        AlertBatchWindowSeconds = Integer(configuration, "ALERT_BATCH_WINDOW_SECONDS", AlertBatchWindowSeconds);
        AlertRepeatIntervalMinutes = Integer(configuration, "ALERT_REPEAT_INTERVAL_MINUTES", AlertRepeatIntervalMinutes);
        AlertResolveGraceCycles = Integer(configuration, "ALERT_RESOLVE_GRACE_CYCLES", AlertResolveGraceCycles);
        AlertSendResolved = Boolean(configuration, "ALERT_SEND_RESOLVED", AlertSendResolved);
        LoadChannels(configuration);
    }

    private void LoadChannels(IConfiguration configuration)
    {
        TelegramEnabled = Boolean(configuration, "TELEGRAM_ENABLED", TelegramEnabled);
        TelegramBotToken = Text(configuration, "TELEGRAM_BOT_TOKEN", TelegramBotToken);
        TelegramChatId = Text(configuration, "TELEGRAM_CHAT_ID", TelegramChatId);
        TelegramMaxMessagesPerMinute = Integer(configuration, "TELEGRAM_MAX_MSG_PER_MIN", TelegramMaxMessagesPerMinute);
        SmtpEnabled = Boolean(configuration, "SMTP_ENABLED", SmtpEnabled);
        SmtpHost = Text(configuration, "SMTP_HOST", SmtpHost);
        SmtpPort = Integer(configuration, "SMTP_PORT", SmtpPort);
        SmtpUser = Text(configuration, "SMTP_USER", SmtpUser);
        SmtpPassword = Text(configuration, "SMTP_PASSWORD", SmtpPassword);
        SmtpFrom = Text(configuration, "SMTP_FROM", SmtpFrom);
        SmtpTo = Text(configuration, "SMTP_TO", SmtpTo);
        SmtpStartTls = Boolean(configuration, "SMTP_STARTTLS", SmtpStartTls);
        DashboardAuthEnabled = Boolean(configuration, "DASHBOARD_AUTH_ENABLED", DashboardAuthEnabled);
        DashboardUser = Text(configuration, "DASHBOARD_USER", DashboardUser);
        DashboardPassword = Text(configuration, "DASHBOARD_PASSWORD", DashboardPassword);
        SnapshotRetentionDays = Integer(configuration, "SNAPSHOT_RETENTION_DAYS", SnapshotRetentionDays);
        EventRetentionDays = Integer(configuration, "EVENT_RETENTION_DAYS", EventRetentionDays);
    }

    public bool IsValid(out string error)
    {
        var errors = new List<string>(loadErrors);
        Required(errors, DatabaseUrl, "DATABASE_URL");
        Required(errors, RabbitMqManagementUrl, "RABBITMQ_MGMT_URL");
        Required(errors, RabbitMqPassword, "RABBITMQ_PASSWORD");
        if (!Uri.TryCreate(RabbitMqManagementUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            errors.Add("RABBITMQ_MGMT_URL must start with http:// or https://");
        if (PollIntervalSeconds < 10) errors.Add("POLL_INTERVAL_SECONDS must be at least 10");
        if (PollTimeoutSeconds < 1 || PollTimeoutSeconds >= PollIntervalSeconds)
            errors.Add("POLL_TIMEOUT_SECONDS must be positive and smaller than POLL_INTERVAL_SECONDS");
        Positive(errors, RuleNoConsumerForMinutes, "RULE_NO_CONSUMER_FOR_MINUTES");
        Positive(errors, RuleNoConsumerMinReady, "RULE_NO_CONSUMER_MIN_READY");
        Positive(errors, ScrapeFailAlertAfter, "SCRAPE_FAIL_ALERT_AFTER");
        Positive(errors, AlertBatchWindowSeconds, "ALERT_BATCH_WINDOW_SECONDS");
        Positive(errors, AlertRepeatIntervalMinutes, "ALERT_REPEAT_INTERVAL_MINUTES");
        if (AlertResolveGraceCycles < 0) errors.Add("ALERT_RESOLVE_GRACE_CYCLES must be at least 0");
        Positive(errors, TelegramMaxMessagesPerMinute, "TELEGRAM_MAX_MSG_PER_MIN");
        Positive(errors, SnapshotRetentionDays, "SNAPSHOT_RETENTION_DAYS");
        Positive(errors, EventRetentionDays, "EVENT_RETENTION_DAYS");
        if (IncludePatterns.Count == 0) errors.Add("QUEUE_INCLUDE_PATTERNS must contain at least one pattern");
        if (TelegramEnabled && (TelegramBotToken.Length == 0 || TelegramChatId.Length == 0))
            errors.Add("TELEGRAM_ENABLED requires TELEGRAM_BOT_TOKEN and TELEGRAM_CHAT_ID");
        if (SmtpEnabled && (SmtpHost.Length == 0 || SmtpFrom.Length == 0 || SmtpRecipients.Count == 0))
            errors.Add("SMTP_ENABLED requires SMTP_HOST, SMTP_FROM and SMTP_TO");
        if (DashboardAuthEnabled && DashboardPassword.Length == 0)
            errors.Add("DASHBOARD_AUTH_ENABLED requires DASHBOARD_PASSWORD");
        error = string.Join("; ", errors);
        return errors.Count == 0;
    }

    private static string[] Csv(string value) =>
        value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static string Text(IConfiguration cfg, string key, string fallback) => cfg[key] ?? fallback;
    private int Integer(IConfiguration cfg, string key, int fallback)
    {
        if (cfg[key] is not { } value) return fallback;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        loadErrors.Add($"{key} must be an integer");
        return fallback;
    }

    private bool Boolean(IConfiguration cfg, string key, bool fallback)
    {
        if (cfg[key] is not { } value) return fallback;
        var parsed = value.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "t" or "yes" or "y" or "on" => true,
            "0" or "false" or "f" or "no" or "n" or "off" => false,
            _ => (bool?)null,
        };
        if (parsed is not null) return parsed.Value;
        loadErrors.Add($"{key} must be true or false");
        return fallback;
    }
    private static void Required(List<string> errors, string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) errors.Add($"{field} is required");
    }
    private static void Positive(List<string> errors, int value, string field)
    {
        if (value < 1) errors.Add($"{field} must be at least 1");
    }
}

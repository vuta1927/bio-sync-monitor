using System.Text.Json;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using BioQueueMonitor.Polling;
using BioQueueMonitor.Web.Api;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>
/// Config screen ("/config") — ported from `page_config()` in `app/web/routes_pages.py`. Reuses
/// <see cref="SecretsStatusBuilder"/> from the `/api/config` handler so the two surfaces can
/// never disagree about which secrets are configured; only `{configured, hint}` ever renders,
/// never a raw secret value (see `tests/test_config_secret_leak.py`).
/// </summary>
internal sealed class ConfigModel(
    ConfigService configService,
    IConfigRepository configRepository,
    OverrideRepository overrideRepository,
    IOptions<SettingsOptions> settingsOptions,
    PollCoordinator pollCoordinator) : DashboardPageModel(settingsOptions, pollCoordinator, configService)
{
    public override string Active => "config";

    public override string Title => "Cấu hình · bio-queue-monitor";

    public RuntimeConfig Cfg { get; private set; } = new();

    public int Version { get; private set; }

    public string UpdatedBy { get; private set; } = "seed";

    public DateTimeOffset? UpdatedAt { get; private set; }

    public IReadOnlyDictionary<string, SecretStatusItem> SecretsStatus { get; private set; } =
        new Dictionary<string, SecretStatusItem>(StringComparer.Ordinal);

    public IReadOnlyList<OverrideRow> Overrides { get; private set; } = [];

    public string CfgJson { get; private set; } = "{}";

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var effective = ConfigSnapshot.Get();
        var row = await configRepository.LoadAsync(cancellationToken);
        Overrides = await overrideRepository.ListAllAsync(cancellationToken);

        Cfg = effective.Runtime;
        Version = effective.Version;
        UpdatedBy = row?.UpdatedBy ?? "seed";
        UpdatedAt = row is null ? null : DatabaseTimestamp.ToOffset(row.UpdatedAt);
        SecretsStatus = SecretsStatusBuilder.Build(Settings);
        CfgJson = JsonSerializer.Serialize(Cfg, ConfigJson.Options);
    }

    public string FormatUpdatedAt() => FormatInstant(UpdatedAt);

    public string SecretHint(string key) =>
        SecretsStatus.TryGetValue(key, out var status) && status.Hint.Length > 0
            ? status.Hint
            : "(chưa cấu hình)";
}

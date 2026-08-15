using BioQueueMonitor.Configuration;
using BioQueueMonitor.Web.Api;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>
/// Parity for `build_secrets_status()` cases in `tests/test_config_secret_leak.py`: an
/// unconfigured secret reports `configured: false` with an empty hint (never a leaked hint of
/// nothing), and a configured secret reports a non-empty hint that still never contains the raw
/// value. `dashboard_password`'s exclusion is separately covered by
/// `ApiConfigCoreEndpointTests.GetConfigNeverContainsConfiguredSecretValuesAndOmitsDashboardPassword`.
/// </summary>
public sealed class SecretsStatusBuilderTests
{
    [Fact]
    public void UnconfiguredSecretReportsNotConfiguredWithEmptyHint()
    {
        var settings = BuildSettings(smtpPassword: string.Empty);

        var status = SecretsStatusBuilder.Build(settings);

        var smtp = status["smtp_password"];
        Assert.False(smtp.Configured);
        Assert.Equal(string.Empty, smtp.Hint);
    }

    [Fact]
    public void ConfiguredSecretReportsConfiguredWithNonEmptyHintThatNeverContainsTheRawValue()
    {
        const string RawValue = "super-secret-smtp-pw";
        var settings = BuildSettings(smtpPassword: RawValue);

        var status = SecretsStatusBuilder.Build(settings);

        var smtp = status["smtp_password"];
        Assert.True(smtp.Configured);
        Assert.NotEqual(string.Empty, smtp.Hint);
        Assert.DoesNotContain(RawValue, smtp.Hint, StringComparison.Ordinal);
    }

    private static SettingsOptions BuildSettings(string smtpPassword)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://u:p@db/monitor",
            ["RABBITMQ_MGMT_URL"] = "https://rabbit.example",
            ["RABBITMQ_PASSWORD"] = "rabbit-secret",
            ["DASHBOARD_PASSWORD"] = "dashboard-secret",
            ["SMTP_PASSWORD"] = smtpPassword,
        }).Build();
        var settings = new SettingsOptions();
        settings.Load(configuration);
        return settings;
    }
}

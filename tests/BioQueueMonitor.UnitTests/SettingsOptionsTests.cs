using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class SettingsOptionsTests
{
    [Fact]
    public void LoadsLegacyNamesCsvAndDefaults()
    {
        var options = Load(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://user:pass@db:5432/monitor",
            ["RABBITMQ_MGMT_URL"] = "https://rabbit.example/",
            ["RABBITMQ_PASSWORD"] = "secret",
            ["DASHBOARD_PASSWORD"] = "dashboard-secret",
            ["RABBITMQ_VHOSTS"] = " /etc, ,/ops ",
        });

        Assert.True(options.IsValid(out var error), error);
        Assert.Equal("https://rabbit.example", options.RabbitMqManagementUrl);
        Assert.Equal(["/etc", "/ops"], options.VhostList);
        Assert.Equal(30, options.PollIntervalSeconds);
        Assert.Equal(18, options.TelegramMaxMessagesPerMinute);
    }

    [Fact]
    public void ValidationNamesFieldsWithoutSecretValues()
    {
        var options = Load(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://user:do-not-leak@db/monitor",
            ["RABBITMQ_MGMT_URL"] = "amqp://wrong",
            ["RABBITMQ_PASSWORD"] = "rabbit-do-not-leak",
            ["POLL_INTERVAL_SECONDS"] = "10",
            ["POLL_TIMEOUT_SECONDS"] = "10",
        });

        Assert.False(options.IsValid(out var error));
        Assert.Contains("RABBITMQ_MGMT_URL", error);
        Assert.Contains("POLL_TIMEOUT_SECONDS", error);
        Assert.DoesNotContain("do-not-leak", error);
    }

    [Fact]
    public void InvalidScalarDoesNotSilentlyUseDefault()
    {
        var options = Load(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://user:pass@db/monitor",
            ["RABBITMQ_MGMT_URL"] = "https://rabbit.example",
            ["RABBITMQ_PASSWORD"] = "secret",
            ["DASHBOARD_PASSWORD"] = "dashboard-secret",
            ["POLL_INTERVAL_SECONDS"] = "not-an-integer",
        });

        Assert.False(options.IsValid(out var error));
        Assert.Contains("POLL_INTERVAL_SECONDS must be an integer", error);
        Assert.DoesNotContain("dashboard-secret", options.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void PostgresUrlNormalizesEscapedCredentials()
    {
        var normalized = PostgresConnectionString.Normalize(
            "postgresql://monitor:p%40ss@db.example:5544/bio%2Dqueue");

        Assert.Contains("Host=db.example", normalized);
        Assert.Contains("Port=5544", normalized);
        Assert.Contains("Database=bio-queue", normalized);
        Assert.Contains("Username=monitor", normalized);
        Assert.Contains("Password=p@ss", normalized);
    }

    [Fact]
    public void PostgresUrlPreservesTlsAndApplicationOptions()
    {
        var normalized = PostgresConnectionString.Normalize(
            "postgresql://monitor:secret@db.example/bioqueue?sslmode=require&application_name=bio+monitor");
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal(SslMode.Require, builder.SslMode);
        Assert.Equal("bio monitor", builder.ApplicationName);
        Assert.Equal(1, builder.MinPoolSize);
        Assert.Equal(5, builder.MaxPoolSize);
    }

    [Theory]
    [InlineData("verify-ca", SslMode.VerifyCA)]
    [InlineData("verify-full", SslMode.VerifyFull)]
    public void PostgresUrlAcceptsLibpqTlsModeNames(string value, SslMode expected)
    {
        var normalized = PostgresConnectionString.Normalize(
            $"postgresql://monitor:secret@db.example/bioqueue?sslmode={value}");

        Assert.Equal(expected, new NpgsqlConnectionStringBuilder(normalized).SslMode);
    }

    [Fact]
    public void PostgresUrlPreservesCertificateAndTargetSessionOptions()
    {
        var normalized = PostgresConnectionString.Normalize(
            "postgresql://monitor:secret@db.example/bioqueue" +
            "?sslrootcert=%2Fcerts%2Froot.pem&sslcert=%2Fcerts%2Fclient.pem" +
            "&sslkey=%2Fcerts%2Fclient.key&target_session_attrs=read-write");
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("/certs/root.pem", builder.RootCertificate);
        Assert.Equal("/certs/client.pem", builder.SslCertificate);
        Assert.Equal("/certs/client.key", builder.SslKey);
        Assert.Equal("read-write", builder.TargetSessionAttributes);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("yes", true)]
    [InlineData("on", true)]
    [InlineData("0", false)]
    [InlineData("no", false)]
    [InlineData("off", false)]
    public void BooleanParsingPreservesPydanticLexicalForms(string value, bool expected)
    {
        var options = Load(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://user:pass@db/monitor",
            ["RABBITMQ_MGMT_URL"] = "https://rabbit.example",
            ["RABBITMQ_PASSWORD"] = "secret",
            ["DASHBOARD_AUTH_ENABLED"] = "0",
            ["RABBITMQ_VERIFY_TLS"] = value,
        });

        Assert.True(options.IsValid(out var error), error);
        Assert.Equal(expected, options.RabbitMqVerifyTls);
    }

    [Fact]
    public void ExplicitPoolLimitsOverrideParityDefaults()
    {
        var normalized = PostgresConnectionString.Normalize(
            "Host=db.example;Database=bioqueue;Maximum Pool Size=12;Minimum Pool Size=2");
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal(2, builder.MinPoolSize);
        Assert.Equal(12, builder.MaxPoolSize);
    }

    private static SettingsOptions Load(IReadOnlyDictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var options = new SettingsOptions();
        options.Load(configuration);
        return options;
    }
}

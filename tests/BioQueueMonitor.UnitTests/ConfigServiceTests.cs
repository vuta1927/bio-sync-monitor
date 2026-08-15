using System.Text.Json;
using System.Text.Json.Nodes;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class ConfigServiceTests
{
    [Fact]
    public async Task ReloadUsesDatabaseOverlayAndEnvironmentForMissingKeys()
    {
        var repository = new FakeConfigRepository
        {
            Row = new ConfigRow("{\"poll_interval_seconds\":45,\"unknown\":true}", 7, DateTime.UtcNow, "admin"),
        };
        var service = Create(repository);

        var effective = await service.ReloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("db", effective.Source);
        Assert.Equal(7, effective.Version);
        Assert.Equal(45, effective.Runtime.PollIntervalSeconds);
        Assert.Equal(["env.*"], effective.Runtime.IncludePatterns);
    }

    [Fact]
    public async Task CorruptRowFallsBackButPreservesVersion()
    {
        var repository = new FakeConfigRepository
        {
            Row = new ConfigRow("not-json", 9, DateTime.UtcNow, "seed"),
        };
        var service = Create(repository);

        var effective = await service.ReloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("env-fallback", effective.Source);
        Assert.Equal(9, effective.Version);
        Assert.Equal(30, effective.Runtime.PollIntervalSeconds);
    }

    [Fact]
    public async Task JsonNullRowIsCorruptAndFallsBackToEnvironment()
    {
        var repository = new FakeConfigRepository
        {
            Row = new ConfigRow("null", 10, DateTime.UtcNow, "seed"),
        };
        var service = Create(repository);

        var effective = await service.ReloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("env-fallback", effective.Source);
        Assert.Equal(10, effective.Version);
        Assert.Equal(30, effective.Runtime.PollIntervalSeconds);
    }

    [Theory]
    [InlineData("{\"include_patterns\":null}")]
    [InlineData("{\"include_patterns\":[null]}")]
    [InlineData("{\"smtp_recipients\":null}")]
    [InlineData("{\"smtp_host\":null}")]
    public async Task TypedNullRowsFallBackToEnvironment(string data)
    {
        var service = Create(new FakeConfigRepository
        {
            Row = new ConfigRow(data, 11, DateTime.UtcNow, "seed"),
        });

        var effective = await service.ReloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("env-fallback", effective.Source);
        Assert.Equal(11, effective.Version);
    }

    [Fact]
    public async Task UnreachableDatabaseKeepsExactCachedSnapshot()
    {
        var repository = new FakeConfigRepository { ThrowOnLoad = true };
        var service = Create(repository);
        var before = service.Get();

        var after = await service.ReloadAsync(TestContext.Current.CancellationToken);

        Assert.Same(before, after);
    }

    [Fact]
    public async Task SaveDropsSecretAndUnknownKeysAndPreservesOtherFields()
    {
        var repository = new FakeConfigRepository { SavedVersion = 2 };
        var service = Create(repository);
        var saved = await service.SaveAsync(new JsonObject
        {
            ["poll_interval_seconds"] = 60,
            ["telegram_bot_token"] = "must-not-persist",
            ["unknown"] = 123,
        }, "admin", 1, TestContext.Current.CancellationToken);

        Assert.Equal(60, saved.Runtime.PollIntervalSeconds);
        Assert.Equal(["env.*"], saved.Runtime.IncludePatterns);
        Assert.DoesNotContain("must-not-persist", repository.SavedData, StringComparison.Ordinal);
        Assert.DoesNotContain("telegram_bot_token", repository.SavedData, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown", repository.SavedData, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaleSaveRaisesConflict()
    {
        var service = Create(new FakeConfigRepository { SavedVersion = null });
        await Assert.ThrowsAsync<ConfigConflictException>(() => service.SaveAsync(
            [], "admin", 99, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InvalidOverlayIsRejectedBeforeRepositoryWrite()
    {
        var repository = new FakeConfigRepository();
        var service = Create(repository);

        var exception = await Assert.ThrowsAsync<ConfigValidationException>(() => service.SaveAsync(
            new JsonObject { ["poll_interval_seconds"] = 1 },
            "admin",
            1,
            TestContext.Current.CancellationToken));

        Assert.Contains("poll_interval_seconds", exception.Errors.Keys);
        Assert.Equal(string.Empty, repository.SavedData);
    }

    [Fact]
    public async Task IncompatibleOverlayTypeUsesValidationException()
    {
        var repository = new FakeConfigRepository();
        var service = Create(repository);

        var exception = await Assert.ThrowsAsync<ConfigValidationException>(() => service.SaveAsync(
            new JsonObject { ["poll_interval_seconds"] = "not-an-integer" },
            "admin",
            1,
            TestContext.Current.CancellationToken));

        Assert.Contains("config", exception.Errors.Keys);
        Assert.Equal(string.Empty, repository.SavedData);
    }

    [Fact]
    public void RuntimeSerializationIsStructurallySecretFree()
    {
        var json = JsonSerializer.Serialize(new RuntimeConfig(), ConfigJson.Options);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("database_url", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RuntimeCollectionsCannotBeMutatedThroughTheirInterfaces()
    {
        var patterns = (IList<string>)new RuntimeConfig().IncludePatterns;

        Assert.Throws<NotSupportedException>(() => patterns[0] = "changed");
    }

    private static ConfigService Create(FakeConfigRepository repository)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://u:p@db/monitor",
            ["RABBITMQ_MGMT_URL"] = "https://rabbit.example",
            ["RABBITMQ_PASSWORD"] = "rabbit-secret",
            ["DASHBOARD_PASSWORD"] = "dashboard-secret",
            ["QUEUE_INCLUDE_PATTERNS"] = "env.*",
        }).Build();
        var settings = new SettingsOptions();
        settings.Load(configuration);
        return new ConfigService(repository, Options.Create(settings), NullLogger<ConfigService>.Instance);
    }

    private sealed class FakeConfigRepository : IConfigRepository
    {
        public ConfigRow? Row { get; init; }
        public bool ThrowOnLoad { get; init; }
        public int? SavedVersion { get; init; } = 2;
        public string SavedData { get; private set; } = string.Empty;
        public Task SeedIfAbsentAsync(string data, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<ConfigRow?> LoadAsync(CancellationToken cancellationToken) => ThrowOnLoad
            ? Task.FromException<ConfigRow?>(new InvalidOperationException("offline"))
            : Task.FromResult(Row);
        public Task<int?> SaveAsync(string data, int expectedVersion, string updatedBy, CancellationToken cancellationToken)
        {
            SavedData = data;
            return Task.FromResult(SavedVersion);
        }
    }
}

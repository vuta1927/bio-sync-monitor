using System.Text.Json;
using System.Text.Json.Nodes;
using BioQueueMonitor.Data.Repositories;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Configuration;

internal sealed class ConfigConflictException(int expectedVersion)
    : Exception($"config was modified by someone else (expected v{expectedVersion})");

internal sealed partial class ConfigService : IConfigSnapshotProvider, IDisposable
{
    private readonly IConfigRepository repository;
    private readonly ILogger<ConfigService> logger;
    private readonly RuntimeConfig environmentDefault;
    private readonly SemaphoreSlim gate = new(1, 1);
    private EffectiveConfig cached;

    public ConfigService(
        IConfigRepository repository,
        IOptions<SettingsOptions> settings,
        ILogger<ConfigService> logger)
    {
        this.repository = repository;
        this.logger = logger;
        environmentDefault = RuntimeConfig.FromSettings(settings.Value);
        cached = new EffectiveConfig(environmentDefault, 0, "env-fallback");
    }

    public EffectiveConfig Get() => Volatile.Read(ref cached);

    public Task SeedIfAbsentAsync(CancellationToken cancellationToken) =>
        repository.SeedIfAbsentAsync(Serialize(environmentDefault), cancellationToken);

    public async Task<EffectiveConfig> ReloadAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            ConfigRow? row;
            try
            {
                row = await repository.LoadAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogReloadFailure(logger, Get().Version, exception.GetType().Name);
                return Get();
            }

            if (row is null)
            {
                return Set(new EffectiveConfig(environmentDefault, 0, "env-fallback"));
            }

            try
            {
                var document = JsonNode.Parse(row.Data)
                    ?? throw new JsonException("runtime config must be a JSON object");
                var runtime = Merge(environmentDefault, document.AsObject());
                return Set(new EffectiveConfig(runtime, row.Version, "db"));
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or ConfigValidationException)
            {
                LogInvalidRow(logger, row.Version, exception.GetType().Name);
                return Set(new EffectiveConfig(environmentDefault, row.Version, "env-fallback"));
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<EffectiveConfig> SaveAsync(
        JsonObject overlay,
        string updatedBy,
        int expectedVersion,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = Get();
            var runtime = Merge(before.Runtime, overlay);
            var newVersion = await repository.SaveAsync(
                Serialize(runtime), expectedVersion, updatedBy, cancellationToken)
                ?? throw new ConfigConflictException(expectedVersion);
            LogSaved(logger, newVersion, updatedBy);
            return Set(new EffectiveConfig(runtime, newVersion, "db"));
        }
        finally
        {
            gate.Release();
        }
    }

    private EffectiveConfig Set(EffectiveConfig value)
    {
        Volatile.Write(ref cached, value);
        return value;
    }

    private static RuntimeConfig Merge(RuntimeConfig baseline, JsonObject? overlay)
    {
        var merged = JsonSerializer.SerializeToNode(baseline, ConfigJson.Options)!.AsObject();
        if (overlay is not null)
        {
            foreach (var item in overlay) merged[item.Key] = item.Value?.DeepClone();
        }

        RuntimeConfig runtime;
        try
        {
            runtime = merged.Deserialize<RuntimeConfig>(ConfigJson.Options)
                ?? throw new JsonException("runtime config deserialized to null");
        }
        catch (JsonException)
        {
            throw new ConfigValidationException(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["config"] = "contains incompatible value types",
            });
        }

        if (!runtime.IsValid(out var errors)) throw new ConfigValidationException(errors);
        return runtime;
    }

    private static string Serialize(RuntimeConfig config) => JsonSerializer.Serialize(config, ConfigJson.Options);

    public void Dispose()
    {
        gate.Dispose();
        GC.SuppressFinalize(this);
    }

    [LoggerMessage(0, LogLevel.Warning, "Config reload failed; keeping cached version {Version}. Error type: {ErrorType}")]
    private static partial void LogReloadFailure(ILogger logger, int version, string errorType);
    [LoggerMessage(1, LogLevel.Error, "App config row version {Version} is invalid; using environment defaults. Error type: {ErrorType}")]
    private static partial void LogInvalidRow(ILogger logger, int version, string errorType);
    [LoggerMessage(2, LogLevel.Information, "Config saved as version {Version} by {UpdatedBy}")]
    private static partial void LogSaved(ILogger logger, int version, string updatedBy);
}

internal sealed class ConfigValidationException(IReadOnlyDictionary<string, string> errors)
    : Exception("runtime config is invalid")
{
    public IReadOnlyDictionary<string, string> Errors { get; } = errors;
}

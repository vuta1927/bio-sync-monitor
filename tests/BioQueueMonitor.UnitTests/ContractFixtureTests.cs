using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed partial class ContractFixtureTests
{
    [Fact]
    public void AllJsonFixturesAreValidAndSynthetic()
    {
        var contracts = FindRepositoryDirectory("contracts");
        var fixtures = Directory.GetFiles(contracts, "*", SearchOption.AllDirectories);

        Assert.NotEmpty(fixtures);
        var relativeFixtures = fixtures
            .Select(fixture => Path.GetRelativePath(contracts, fixture).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);
        var requiredFixtures = new HashSet<string>(StringComparer.Ordinal)
        {
            "alerts/firing-batch.json",
            "alerts/telegram-message.txt",
            "config/runtime-config-defaults.json",
            "http/representative-responses.json",
            "http/routes.json",
            "rabbitmq/queues-response.json",
            "ui/layout-shell.html",
            "ui/required-selectors.json",
        };
        Assert.Subset(relativeFixtures, requiredFixtures);

        foreach (var fixture in fixtures)
        {
            var content = File.ReadAllText(fixture);
            if (Path.GetExtension(fixture).Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                using var _ = JsonDocument.Parse(content);
            }

            Assert.DoesNotContain("guest:guest", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("postgresql://", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(SecretPatternRegex(), content);
        }
    }

    [Fact]
    public void FrozenRoutesSelectorsAndMessageAreExact()
    {
        var contracts = FindRepositoryDirectory("contracts");
        using var routes = JsonDocument.Parse(File.ReadAllText(Path.Combine(contracts, "http", "routes.json")));
        var apiRoutes = routes.RootElement.GetProperty("json").EnumerateArray().ToArray();
        var pages = routes.RootElement.GetProperty("pages").EnumerateArray().ToArray();
        Assert.Equal(18, apiRoutes.Length);
        Assert.Equal(6, pages.Length);
        Assert.Equal("Basic", routes.RootElement.GetProperty("authentication").GetProperty("scheme").GetString());
        Assert.Equal(
            "UTC ISO-8601",
            routes.RootElement.GetProperty("serialization").GetProperty("timestamps").GetString());

        using var selectorsDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(contracts, "ui", "required-selectors.json")));
        var html = File.ReadAllText(Path.Combine(contracts, "ui", "layout-shell.html"));
        foreach (var selector in selectorsDocument.RootElement.GetProperty("selectors").EnumerateArray())
        {
            var id = selector.GetString()![1..];
            Assert.Contains($"id=\"{id}\"", html, StringComparison.Ordinal);
        }

        var telegram = File.ReadAllText(Path.Combine(contracts, "alerts", "telegram-message.txt"));
        Assert.StartsWith("🚨 [bio-queue-monitor] 1 cảnh báo — 09:15 15/08", telegram);
        Assert.Contains("• /synthetic orders.synthetic — 10 msg chờ, 0 consumer, 10 phút", telegram);
        Assert.EndsWith("Nhắc lại sau 4h nếu chưa xử lý.", telegram.TrimEnd());
        Assert.True(telegram.Length <= 4096);
    }

    [Fact]
    public void DotNetMigrationsRemainByteForByteEqualToPythonMigrations()
    {
        var repository = FindRepositoryRoot();
        var pythonDirectory = Path.Combine(repository, "app", "db", "migrations");
        var dotnetDirectory = Path.Combine(repository, "src", "BioQueueMonitor", "Data", "Migrations");
        var pythonFiles = Directory.GetFiles(pythonDirectory, "*.sql").Order(StringComparer.Ordinal).ToArray();
        var dotnetFiles = Directory.GetFiles(dotnetDirectory, "*.sql").Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(pythonFiles.Select(Path.GetFileName), dotnetFiles.Select(Path.GetFileName));
        for (var index = 0; index < pythonFiles.Length; index++)
        {
            Assert.Equal(File.ReadAllBytes(pythonFiles[index]), File.ReadAllBytes(dotnetFiles[index]));
        }
    }

    [Fact]
    public void ParityManifestMapsEveryPythonTest()
    {
        var repository = FindRepositoryRoot();
        var manifestPath = Path.Combine(
            repository,
            "plans",
            "260815-0915-dotnet10-parity-rewrite",
            "parity-manifest.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var entries = manifest.RootElement.GetProperty("tests").EnumerateArray().ToArray();
        var sources = entries.Select(entry => entry.GetProperty("source").GetString()).ToArray();
        var discovered = DiscoverPythonTests(repository);
        var mapped = sources
            .Select(source => ManifestLineNumberRegex().Replace(source!, "::"))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(229, manifest.RootElement.GetProperty("source_test_count").GetInt32());
        Assert.Equal(229, entries.Length);
        Assert.Equal(entries.Length, sources.Distinct(StringComparer.Ordinal).Count());
        Assert.True(discovered.SetEquals(mapped), "Parity manifest must map every Python test.");
        var allowedStatuses = manifest.RootElement
            .GetProperty("allowed_statuses")
            .EnumerateArray()
            .Select(status => status.GetString())
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(entries, entry =>
        {
            var status = entry.GetProperty("status").GetString();
            Assert.Contains(status, allowedStatuses);
            if (status != "pending")
            {
                Assert.False(
                    entry.GetProperty("evidence").ValueKind is JsonValueKind.Null,
                    "Completed parity entries require evidence.");
            }
        });
    }

    private static HashSet<string> DiscoverPythonTests(string repository)
    {
        var testsRoot = Path.Combine(repository, "tests");
        var discovered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(testsRoot, "*.py", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(repository, file).Replace('\\', '/');
            foreach (Match match in PythonTestRegex().Matches(File.ReadAllText(file)))
            {
                discovered.Add($"{relative}::{match.Groups[1].Value}");
            }
        }

        return discovered;
    }

    [GeneratedRegex(@":\d+::")]
    private static partial Regex ManifestLineNumberRegex();

    [GeneratedRegex(@"(?m)^(?:async )?def (test_[A-Za-z0-9_]+)\(")]
    private static partial Regex PythonTestRegex();

    [GeneratedRegex(
        @"(?im)(-----BEGIN [A-Z ]*PRIVATE KEY-----|authorization\s*[:=]\s*(?:basic|bearer)\s+|\b\d{8,10}:[A-Za-z0-9_-]{20,}\b|password\s*=\s*[^;\s]+)")]
    private static partial Regex SecretPatternRegex();

    private static string FindRepositoryDirectory(string child)
    {
        return Path.Combine(FindRepositoryRoot(), child);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "BioQueueMonitor.slnx")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new DirectoryNotFoundException("repository root");
    }

}

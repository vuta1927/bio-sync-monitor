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
    public void DotNetMigrationsAreCompleteAndOrdered()
    {
        // The Python source (app/db/migrations) that these files were once byte-for-byte
        // verified against was removed in the Phase 7 cutover (see deviation-ledger.md and
        // plans/260815-0915-dotnet10-parity-rewrite/reports/ for the historical comparison
        // evidence) — this now guards structural integrity of the migration set itself.
        var repository = FindRepositoryRoot();
        var dotnetDirectory = Path.Combine(repository, "src", "BioQueueMonitor", "Data", "Migrations");
        var dotnetFiles = Directory.GetFiles(dotnetDirectory, "*.sql")
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "001-init-queue-tables.sql",
                "002-runtime-config.sql",
                "003-dlq-events.sql",
                "004-alerts.sql",
                "005-report-indexes.sql",
            ],
            dotnetFiles);
    }

    [Fact]
    public void ParityManifestIsStructurallyValidAndFullyEvidenced()
    {
        // The live Python test suite this manifest was built and verified against was
        // removed in the Phase 7 cutover — it now stands as frozen historical evidence
        // (229 Python scenarios mapped to their C# counterparts) rather than a live
        // comparison target, so this only guards the manifest's own structural invariants.
        var repository = FindRepositoryRoot();
        var manifestPath = Path.Combine(
            repository,
            "plans",
            "260815-0915-dotnet10-parity-rewrite",
            "parity-manifest.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var entries = manifest.RootElement.GetProperty("tests").EnumerateArray().ToArray();
        var sources = entries.Select(entry => entry.GetProperty("source").GetString()).ToArray();

        Assert.Equal(229, manifest.RootElement.GetProperty("source_test_count").GetInt32());
        Assert.Equal(229, entries.Length);
        Assert.Equal(entries.Length, sources.Distinct(StringComparer.Ordinal).Count());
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

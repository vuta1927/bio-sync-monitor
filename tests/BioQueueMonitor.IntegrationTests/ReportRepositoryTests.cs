using BioQueueMonitor.Data;
using BioQueueMonitor.Data.Repositories;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// ReportRepository SQL correctness against a real Postgres — scenario-by-scenario parity for
/// `tests/test_report_queries.py`. The `date_trunc(... AT TIME ZONE tz)` timezone-bucketing logic
/// can't be meaningfully unit-tested with a fake; a fake would just re-assert the same SQL in C#.
/// Each fact spins its own disposable container (mirrors <c>DatabaseCompatibilityTests</c>) so the
/// scenarios stay independent instead of sharing mutable rows across a fixture.
/// </summary>
public sealed class ReportRepositoryTests
{
    [Fact]
    public async Task DlqEventAtLocalMidnightPlusOneHourLandsOnItsLocalDayNotTheUtcDay()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await MigratedDatabase.StartAsync(cancellationToken);
        var dataSource = database.DataSource;

        // 2026-03-10 01:00 +07 == 2026-03-09 18:00 UTC — the classic off-by-one boundary where
        // bucketing by the UTC day (instead of the local day) would silently misfile the event
        // onto the wrong calendar day.
        var eventAt = new DateTimeOffset(2026, 3, 9, 18, 0, 0, TimeSpan.Zero);
        var dlqRepository = new DlqEventRepository(dataSource);
        await dlqRepository.InsertBatchAsync(
            [new DlqEventRow(eventAt, "/", "q", 3, 3, "publish_counter")], cancellationToken);

        var reportRepository = new ReportRepository(dataSource);
        var rows = await reportRepository.DailySummaryAsync(400, "Asia/Ho_Chi_Minh", cancellationToken);

        var vietnamTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        var expectedLocalDay = TimeZoneInfo.ConvertTime(eventAt, vietnamTimeZone).Date;
        var utcDay = eventAt.UtcDateTime.Date;
        Assert.NotEqual(expectedLocalDay, utcDay); // sanity: this boundary case actually differs
        Assert.Contains(rows, row => row.Period.Date == expectedLocalDay && row.DlqEvents > 0);
        Assert.DoesNotContain(rows, row => row.Period.Date == utcDay && row.DlqEvents > 0);
    }

    [Fact]
    public async Task TopQueuesRanksByEventCountNotSummedDelta()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await MigratedDatabase.StartAsync(cancellationToken);
        var dataSource = database.DataSource;
        var dlqRepository = new DlqEventRepository(dataSource);
        var now = DateTimeOffset.UtcNow;

        // "busy" needs more rows, not just a bigger single delta, to legitimately outrank "quiet".
        await dlqRepository.InsertBatchAsync(
        [
            new DlqEventRow(now, "/", "busy", 1, 1, "publish_counter"),
            new DlqEventRow(now, "/", "busy", 1, 1, "publish_counter"),
            new DlqEventRow(now, "/", "busy", 1, 1, "publish_counter"),
            new DlqEventRow(now, "/", "quiet", 1, 1, "publish_counter"),
        ], cancellationToken);

        var reportRepository = new ReportRepository(dataSource);
        var rows = await reportRepository.TopQueuesAsync(1, cancellationToken: cancellationToken);

        var names = rows.Select(row => row.Queue).ToList();
        Assert.True(names.IndexOf("busy") < names.IndexOf("quiet"));
    }

    [Fact]
    public async Task AlertFiringMinutesComputesDurationFromStartedAtToResolvedAt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await MigratedDatabase.StartAsync(cancellationToken);
        var dataSource = database.DataSource;
        var now = DateTimeOffset.UtcNow;
        var started = now.AddMinutes(-10);

        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO alerts (dedup_key, rule, vhost, queue, state, severity, " +
                "first_seen, started_at, last_seen, resolved_at, notify_count, event_total) " +
                "VALUES (@dedupKey, 'no_consumer_backlog', '/', 'q', 'resolved', 'warning', " +
                "@started, @started, @now, @now, 0, 0)",
                new { dedupKey = "test:report-firing-minutes", started = started.UtcDateTime, now = now.UtcDateTime },
                cancellationToken: cancellationToken));
        }

        var reportRepository = new ReportRepository(dataSource);
        var rows = await reportRepository.AlertFiringMinutesAsync(1, cancellationToken);

        var row = Assert.Single(rows, r => r.Rule == "no_consumer_backlog");
        Assert.True(row.FiringMinutes >= 9.9m); // ~10 minutes, allow small scheduling slack
    }

    [Fact]
    public async Task DailySummaryReturnsEmptyListWithoutCrashWhenNoData()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await MigratedDatabase.StartAsync(cancellationToken);
        var reportRepository = new ReportRepository(database.DataSource);

        var rows = await reportRepository.DailySummaryAsync(1, "UTC", cancellationToken);

        Assert.NotNull(rows);
        Assert.Empty(rows);
    }

    /// <summary>Owns both the Postgres testcontainer and its <see cref="NpgsqlDataSource"/> so a
    /// single `await using` disposes both — avoids leaking a running container per fact.</summary>
    private sealed class MigratedDatabase(PostgreSqlContainer container, NpgsqlDataSource dataSource) : IAsyncDisposable
    {
        public NpgsqlDataSource DataSource { get; } = dataSource;

        public static async Task<MigratedDatabase> StartAsync(CancellationToken cancellationToken)
        {
            var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
            await container.StartAsync(cancellationToken);
            var dataSource = NpgsqlDataSource.Create(container.GetConnectionString());
            await new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance).RunAsync(cancellationToken);
            return new MigratedDatabase(container, dataSource);
        }

        public async ValueTask DisposeAsync()
        {
            await DataSource.DisposeAsync();
            await container.DisposeAsync();
        }
    }
}

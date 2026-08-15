using Dapper;
using Npgsql;

namespace BioQueueMonitor.Data.Repositories;

internal sealed class ReportRepository(NpgsqlDataSource dataSource)
{
    public Task<IReadOnlyList<PeriodSummaryRow>> DailySummaryAsync(
        int days,
        string timezone,
        CancellationToken cancellationToken)
    {
        const string sql =
            "WITH periods AS (" +
            " SELECT date_trunc('day', ts AT TIME ZONE @timezone) AS period, " +
            " count(*) AS dlq_events, coalesce(sum(delta), 0) AS dlq_delta " +
            " FROM dlq_events WHERE ts > now() - make_interval(days => @days) " +
            " GROUP BY period" +
            "), alerts_by_period AS (" +
            " SELECT date_trunc('day', first_seen AT TIME ZONE @timezone) AS period, " +
            " count(*) AS alerts FROM alerts " +
            " WHERE first_seen > now() - make_interval(days => @days) GROUP BY period" +
            ") SELECT coalesce(p.period, a.period) AS Period, " +
            " coalesce(p.dlq_events, 0) AS DlqEvents, " +
            " coalesce(p.dlq_delta, 0) AS DlqDelta, coalesce(a.alerts, 0) AS Alerts " +
            "FROM periods p FULL OUTER JOIN alerts_by_period a ON p.period = a.period " +
            "ORDER BY Period DESC";
        return QueryPeriodsAsync(sql, new { days, timezone }, cancellationToken);
    }

    public Task<IReadOnlyList<PeriodSummaryRow>> WeeklySummaryAsync(
        int weeks,
        string timezone,
        CancellationToken cancellationToken)
    {
        var days = checked(weeks * 7);
        const string sql =
            "WITH periods AS (" +
            " SELECT date_trunc('week', ts AT TIME ZONE @timezone) AS period, " +
            " count(*) AS dlq_events, coalesce(sum(delta), 0) AS dlq_delta " +
            " FROM dlq_events WHERE ts > now() - make_interval(days => @days) " +
            " GROUP BY period" +
            "), alerts_by_period AS (" +
            " SELECT date_trunc('week', first_seen AT TIME ZONE @timezone) AS period, " +
            " count(*) AS alerts FROM alerts " +
            " WHERE first_seen > now() - make_interval(days => @days) GROUP BY period" +
            ") SELECT coalesce(p.period, a.period) AS Period, " +
            " coalesce(p.dlq_events, 0) AS DlqEvents, " +
            " coalesce(p.dlq_delta, 0) AS DlqDelta, coalesce(a.alerts, 0) AS Alerts " +
            "FROM periods p FULL OUTER JOIN alerts_by_period a ON p.period = a.period " +
            "ORDER BY Period DESC";
        return QueryPeriodsAsync(sql, new { days, timezone }, cancellationToken);
    }

    public async Task<IReadOnlyList<TopQueueRow>> TopQueuesAsync(
        int days,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        const string sql =
            "WITH dlq AS (" +
            " SELECT vhost, queue, count(*) AS dlq_events, coalesce(sum(delta), 0) AS dlq_delta " +
            " FROM dlq_events WHERE ts > now() - make_interval(days => @days) " +
            " GROUP BY vhost, queue" +
            "), incidents AS (" +
            " SELECT vhost, queue, count(*) AS incidents, " +
            " sum(extract(epoch FROM coalesce(resolved_at, now()) - started_at)) " +
            " AS firing_seconds FROM alerts " +
            " WHERE first_seen > now() - make_interval(days => @days) " +
            " AND started_at IS NOT NULL GROUP BY vhost, queue" +
            ") SELECT coalesce(dlq.vhost, i.vhost) AS Vhost, " +
            " coalesce(dlq.queue, i.queue) AS Queue, " +
            " coalesce(dlq.dlq_events, 0) AS DlqEvents, " +
            " coalesce(dlq.dlq_delta, 0) AS DlqDelta, " +
            " coalesce(i.incidents, 0) AS Incidents, " +
            " coalesce(i.firing_seconds, 0) AS FiringSeconds " +
            "FROM dlq FULL OUTER JOIN incidents i " +
            "ON dlq.vhost = i.vhost AND dlq.queue = i.queue " +
            "ORDER BY (coalesce(dlq.dlq_events, 0) + coalesce(i.incidents, 0)) DESC " +
            "LIMIT @limit";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<TopQueueRow>(new CommandDefinition(
            sql, new { days, limit }, cancellationToken: cancellationToken));
        return rows.AsList();
    }

    public async Task<IReadOnlyList<AlertFiringMinutesRow>> AlertFiringMinutesAsync(
        int days,
        CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT rule AS Rule, count(*) AS Incidents, " +
            "sum(extract(epoch FROM coalesce(resolved_at, now()) - started_at)) " +
            "/ 60 AS FiringMinutes FROM alerts " +
            "WHERE first_seen > now() - make_interval(days => @days) " +
            "AND started_at IS NOT NULL GROUP BY rule ORDER BY FiringMinutes DESC";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<AlertFiringMinutesRow>(new CommandDefinition(
            sql, new { days }, cancellationToken: cancellationToken));
        return rows.AsList();
    }

    private async Task<IReadOnlyList<PeriodSummaryRow>> QueryPeriodsAsync(
        string sql,
        object parameters,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<PeriodSummaryRow>(new CommandDefinition(
            sql, parameters, cancellationToken: cancellationToken));
        return rows.AsList();
    }
}

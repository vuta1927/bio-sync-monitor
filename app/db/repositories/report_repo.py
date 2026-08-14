"""Report queries: pure SQL over existing tables (no new aggregation pipeline).

All day/week bucketing converts to `display_timezone` in SQL first — an event
at 23:30 local time must land on that local day, not roll into UTC's next day.
"""

import asyncpg


class ReportRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def daily_summary(self, days: int, tz: str) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "WITH days AS ("
            "  SELECT date_trunc('day', ts AT TIME ZONE $2) AS day, "
            "         count(*) AS dlq_events, coalesce(sum(delta), 0) AS dlq_delta "
            "  FROM dlq_events WHERE ts > now() - make_interval(days => $1) "
            "  GROUP BY day"
            "), alerts_by_day AS ("
            "  SELECT date_trunc('day', first_seen AT TIME ZONE $2) AS day, count(*) AS alerts "
            "  FROM alerts WHERE first_seen > now() - make_interval(days => $1) "
            "  GROUP BY day"
            ") "
            "SELECT coalesce(d.day, a.day) AS day, "
            "coalesce(d.dlq_events, 0) AS dlq_events, coalesce(d.dlq_delta, 0) AS dlq_delta, "
            "coalesce(a.alerts, 0) AS alerts "
            "FROM days d FULL OUTER JOIN alerts_by_day a ON d.day = a.day "
            "ORDER BY day DESC",
            days, tz,
        )

    async def weekly_summary(self, weeks: int, tz: str) -> list[asyncpg.Record]:
        days = weeks * 7
        return await self._pool.fetch(
            "WITH weeks AS ("
            "  SELECT date_trunc('week', ts AT TIME ZONE $2) AS week, "
            "         count(*) AS dlq_events, coalesce(sum(delta), 0) AS dlq_delta "
            "  FROM dlq_events WHERE ts > now() - make_interval(days => $1) "
            "  GROUP BY week"
            "), alerts_by_week AS ("
            "  SELECT date_trunc('week', first_seen AT TIME ZONE $2) AS week, count(*) AS alerts "
            "  FROM alerts WHERE first_seen > now() - make_interval(days => $1) "
            "  GROUP BY week"
            ") "
            "SELECT coalesce(w.week, a.week) AS week, "
            "coalesce(w.dlq_events, 0) AS dlq_events, coalesce(w.dlq_delta, 0) AS dlq_delta, "
            "coalesce(a.alerts, 0) AS alerts "
            "FROM weeks w FULL OUTER JOIN alerts_by_week a ON w.week = a.week "
            "ORDER BY week DESC",
            days, tz,
        )

    async def top_queues(self, days: int, limit: int = 20) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "WITH dlq AS ("
            "  SELECT vhost, queue, count(*) AS dlq_events, coalesce(sum(delta), 0) AS dlq_delta "
            "  FROM dlq_events WHERE ts > now() - make_interval(days => $1) "
            "  GROUP BY vhost, queue"
            "), inc AS ("
            "  SELECT vhost, queue, count(*) AS incidents, "
            "  sum(extract(epoch FROM coalesce(resolved_at, now()) - started_at)) "
            "  AS firing_seconds "
            "  FROM alerts WHERE first_seen > now() - make_interval(days => $1) "
            "  AND started_at IS NOT NULL "
            "  GROUP BY vhost, queue"
            ") "
            "SELECT coalesce(dlq.vhost, inc.vhost) AS vhost, "
            "coalesce(dlq.queue, inc.queue) AS queue, "
            "coalesce(dlq.dlq_events, 0) AS dlq_events, coalesce(dlq.dlq_delta, 0) AS dlq_delta, "
            "coalesce(inc.incidents, 0) AS incidents, "
            "coalesce(inc.firing_seconds, 0) AS firing_seconds "
            "FROM dlq FULL OUTER JOIN inc ON dlq.vhost = inc.vhost AND dlq.queue = inc.queue "
            "ORDER BY (coalesce(dlq.dlq_events, 0) + coalesce(inc.incidents, 0)) DESC "
            "LIMIT $2",
            days, limit,
        )

    async def alert_firing_minutes(self, days: int) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "SELECT rule, count(*) AS incidents, "
            "sum(extract(epoch FROM coalesce(resolved_at, now()) - started_at)) "
            "/ 60 AS firing_minutes "
            "FROM alerts WHERE first_seen > now() - make_interval(days => $1) "
            "AND started_at IS NOT NULL "
            "GROUP BY rule ORDER BY firing_minutes DESC",
            days,
        )

"""dlq_events repository: audit log write + read helpers for reports/dashboard."""

import asyncpg

from app.rules.condition import DlqEvent


class DlqEventRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def insert_batch(self, events: list[DlqEvent]) -> None:
        if not events:
            return
        await self._pool.executemany(
            "INSERT INTO dlq_events (ts, vhost, queue, delta, total_messages, detect_method) "
            "VALUES ($1,$2,$3,$4,$5,$6)",
            [(e.ts, e.vhost, e.queue, e.delta, e.total_messages, e.detect_method) for e in events],
        )

    async def list_recent(self, limit: int = 100) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "SELECT ts, vhost, queue, delta, total_messages, detect_method "
            "FROM dlq_events ORDER BY ts DESC LIMIT $1",
            limit,
        )

    async def list_filtered(
        self, *, queue: str | None, days: int, limit: int, offset: int
    ) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "SELECT ts, vhost, queue, delta, total_messages, detect_method FROM dlq_events "
            "WHERE ts > now() - make_interval(days => $1) "
            "AND ($2::text IS NULL OR queue = $2) "
            "ORDER BY ts DESC LIMIT $3 OFFSET $4",
            days, queue, limit, offset,
        )

    async def count_filtered(self, *, queue: str | None, days: int) -> int:
        return await self._pool.fetchval(
            "SELECT count(*) FROM dlq_events WHERE ts > now() - make_interval(days => $1) "
            "AND ($2::text IS NULL OR queue = $2)",
            days, queue,
        )

    async def daily_counts(self, days: int = 14) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "SELECT date_trunc('day', ts) AS day, sum(delta) AS total_delta, count(*) AS events "
            "FROM dlq_events WHERE ts > now() - make_interval(days => $1) "
            "GROUP BY day ORDER BY day",
            days,
        )

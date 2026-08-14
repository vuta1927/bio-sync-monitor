"""poll_runs repository: outcome of each poll cycle (feeds the scrape-fail rule)."""

from datetime import datetime

import asyncpg


class PollRunRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def insert(
        self, ts: datetime, ok: bool, duration_ms: int, queue_count: int, error: str | None
    ) -> None:
        # error truncated: must never echo credentials or grow unbounded
        await self._pool.execute(
            "INSERT INTO poll_runs (ts, ok, duration_ms, queue_count, error) "
            "VALUES ($1,$2,$3,$4,$5)",
            ts, ok, duration_ms, queue_count, error[:500] if error else None,
        )

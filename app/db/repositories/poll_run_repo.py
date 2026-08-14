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

    async def leading_failure_count(self, limit: int = 50) -> int:
        """Consecutive failures at the tail of history, most recent first.
        Lets the scrape-failure tracker survive a restart mid-outage."""
        rows = await self._pool.fetch(
            "SELECT ok FROM poll_runs ORDER BY ts DESC LIMIT $1", limit
        )
        count = 0
        for row in rows:
            if row["ok"]:
                break
            count += 1
        return count

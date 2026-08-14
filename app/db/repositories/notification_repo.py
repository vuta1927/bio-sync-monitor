"""alert_notifications repository: audit log of every dispatch/test-send attempt."""

from datetime import datetime

import asyncpg


class NotificationRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def insert(
        self, *, ts: datetime, channel: str, kind: str, alert_ids: list[int],
        status: str, error: str | None, preview: str,
    ) -> None:
        await self._pool.execute(
            "INSERT INTO alert_notifications "
            "(ts, channel, kind, alert_ids, status, error, preview) "
            "VALUES ($1,$2,$3,$4,$5,$6,$7)",
            ts, channel, kind, alert_ids, status, error[:500] if error else None, preview[:500],
        )

    async def list_recent(self, limit: int = 100) -> list[asyncpg.Record]:
        return await self._pool.fetch(
            "SELECT ts, channel, kind, alert_ids, status, error, preview "
            "FROM alert_notifications ORDER BY ts DESC LIMIT $1", limit
        )

    async def last_test_at(self, channel: str) -> datetime | None:
        row = await self._pool.fetchrow(
            "SELECT ts FROM alert_notifications WHERE channel=$1 AND kind='test' "
            "ORDER BY ts DESC LIMIT 1", channel
        )
        return row["ts"] if row else None

"""queue_state repository: durable last-observed value per queue.

Persisted (not in-memory) so a restart neither re-fires DLQ events for old
messages nor silently misses new ones.
"""

from dataclasses import dataclass
from datetime import datetime

import asyncpg

from app.db.repositories.snapshot_repo import _rowcount
from app.rabbitmq.queue_sample import QueueSample


@dataclass(frozen=True)
class PrevState:
    last_ts: datetime
    messages: int
    messages_ready: int
    messages_unacked: int
    consumers: int
    publish_total: int | None
    is_dlq: bool


StateKey = tuple[str, str]  # (vhost, queue)


class QueueStateRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def load_all(self) -> dict[StateKey, PrevState]:
        rows = await self._pool.fetch(
            "SELECT vhost, queue, last_ts, messages, messages_ready, messages_unacked, "
            "consumers, publish_total, is_dlq FROM queue_state"
        )
        return {
            (row["vhost"], row["queue"]): PrevState(
                last_ts=row["last_ts"],
                messages=row["messages"],
                messages_ready=row["messages_ready"],
                messages_unacked=row["messages_unacked"],
                consumers=row["consumers"],
                publish_total=row["publish_total"],
                is_dlq=row["is_dlq"],
            )
            for row in rows
        }

    async def upsert_batch(self, ts: datetime, samples: list[QueueSample]) -> None:
        if not samples:
            return
        await self._pool.executemany(
            "INSERT INTO queue_state (vhost, queue, last_ts, messages, messages_ready, "
            "messages_unacked, consumers, publish_total, is_dlq) "
            "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9) "
            "ON CONFLICT (vhost, queue) DO UPDATE SET last_ts=EXCLUDED.last_ts, "
            "messages=EXCLUDED.messages, messages_ready=EXCLUDED.messages_ready, "
            "messages_unacked=EXCLUDED.messages_unacked, consumers=EXCLUDED.consumers, "
            "publish_total=EXCLUDED.publish_total, is_dlq=EXCLUDED.is_dlq",
            [
                (s.vhost, s.name, ts, s.messages, s.messages_ready, s.messages_unacked,
                 s.consumers, s.publish_total, s.is_dlq)
                for s in samples
            ],
        )

    async def delete_absent_since(self, days: int) -> int:
        """Rows whose last_ts is older than retention ⇒ queue was deleted upstream."""
        tag = await self._pool.execute(
            "DELETE FROM queue_state WHERE last_ts < now() - make_interval(days => $1)", days
        )
        return _rowcount(tag)

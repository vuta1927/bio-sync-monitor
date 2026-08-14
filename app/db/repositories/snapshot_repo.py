"""queue_snapshots repository: append-only history + retention cleanup."""

from datetime import datetime

import asyncpg

from app.rabbitmq.queue_sample import QueueSample


def _rowcount(command_tag: str) -> int:
    try:
        return int(command_tag.rsplit(" ", 1)[-1])
    except (ValueError, IndexError):
        return 0


class SnapshotRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def insert_batch(self, ts: datetime, samples: list[QueueSample]) -> None:
        if not samples:
            return
        await self._pool.executemany(
            "INSERT INTO queue_snapshots (ts, vhost, queue, messages, messages_ready, "
            "messages_unacked, consumers, publish_rate, deliver_rate, ack_rate, is_dlq) "
            "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)",
            [
                (ts, s.vhost, s.name, s.messages, s.messages_ready, s.messages_unacked,
                 s.consumers, s.publish_rate, s.deliver_rate, s.ack_rate, s.is_dlq)
                for s in samples
            ],
        )

    async def delete_older_than(self, days: int) -> int:
        tag = await self._pool.execute(
            "DELETE FROM queue_snapshots WHERE ts < now() - make_interval(days => $1)", days
        )
        return _rowcount(tag)

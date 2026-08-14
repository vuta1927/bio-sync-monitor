"""alerts repository: durable pending/firing/resolved lifecycle rows.

Each transition is written with its own statement rather than one multi-row
transaction per reconcile() call — the service runs single-instance (advisory
lock, phase 02) and single-flight (poll_service), so concurrent writers aren't
a real risk here, and per-row statements keep the FakeAlertRepo test double
trivial to write. The DB-level partial unique index (not app logic) is what
actually guarantees "at most one active alert per dedup_key".
"""

import json
from dataclasses import dataclass, field
from datetime import datetime

import asyncpg


@dataclass
class AlertRow:
    id: int | None
    dedup_key: str
    rule: str
    vhost: str
    queue: str
    state: str  # "pending" | "firing" | "resolved"
    severity: str
    first_seen: datetime
    started_at: datetime | None
    last_seen: datetime
    resolved_at: datetime | None
    last_notified_at: datetime | None
    notify_count: int
    event_total: int
    labels: dict = field(default_factory=dict)
    annotations: dict = field(default_factory=dict)


def _as_dict(value) -> dict:
    return json.loads(value) if isinstance(value, str) else (value or {})


def _row_to_alert(row: asyncpg.Record) -> AlertRow:
    return AlertRow(
        id=row["id"], dedup_key=row["dedup_key"], rule=row["rule"],
        vhost=row["vhost"], queue=row["queue"], state=row["state"],
        severity=row["severity"], first_seen=row["first_seen"], started_at=row["started_at"],
        last_seen=row["last_seen"], resolved_at=row["resolved_at"],
        last_notified_at=row["last_notified_at"], notify_count=row["notify_count"],
        event_total=row["event_total"], labels=_as_dict(row["labels"]),
        annotations=_as_dict(row["annotations"]),
    )


class AlertRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def load_active(self) -> dict[str, AlertRow]:
        rows = await self._pool.fetch("SELECT * FROM alerts WHERE state <> 'resolved'")
        return {row["dedup_key"]: _row_to_alert(row) for row in rows}

    async def insert(self, row: AlertRow) -> int:
        rec = await self._pool.fetchrow(
            "INSERT INTO alerts (dedup_key, rule, vhost, queue, state, severity, first_seen, "
            "started_at, last_seen, event_total, labels, annotations) "
            "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11::jsonb,$12::jsonb) RETURNING id",
            row.dedup_key, row.rule, row.vhost, row.queue, row.state, row.severity,
            row.first_seen, row.started_at, row.last_seen, row.event_total,
            json.dumps(row.labels), json.dumps(row.annotations),
        )
        return rec["id"]

    async def update(self, row: AlertRow) -> None:
        await self._pool.execute(
            "UPDATE alerts SET state=$2, started_at=$3, last_seen=$4, resolved_at=$5, "
            "last_notified_at=$6, notify_count=$7, event_total=$8, annotations=$9::jsonb "
            "WHERE id=$1",
            row.id, row.state, row.started_at, row.last_seen, row.resolved_at,
            row.last_notified_at, row.notify_count, row.event_total, json.dumps(row.annotations),
        )

    async def delete(self, alert_id: int) -> None:
        await self._pool.execute("DELETE FROM alerts WHERE id = $1", alert_id)

    async def touch_notified(self, alert_ids: list[int], now: datetime) -> None:
        if not alert_ids:
            return
        await self._pool.execute(
            "UPDATE alerts SET last_notified_at=$2, notify_count=notify_count+1 "
            "WHERE id = ANY($1::bigint[])",
            alert_ids, now,
        )

    async def firing_unnotified(self) -> list[AlertRow]:
        rows = await self._pool.fetch(
            "SELECT * FROM alerts WHERE state='firing' AND last_notified_at IS NULL"
        )
        return [_row_to_alert(row) for row in rows]

    async def list_history(self, limit: int = 200) -> list[AlertRow]:
        rows = await self._pool.fetch(
            "SELECT * FROM alerts ORDER BY first_seen DESC LIMIT $1", limit
        )
        return [_row_to_alert(row) for row in rows]

    async def list_filtered(
        self, *, state: str | None, rule: str | None, limit: int, offset: int
    ) -> list[AlertRow]:
        rows = await self._pool.fetch(
            "SELECT * FROM alerts WHERE ($1::text IS NULL OR state = $1) "
            "AND ($2::text IS NULL OR rule = $2) "
            "ORDER BY first_seen DESC LIMIT $3 OFFSET $4",
            state, rule, limit, offset,
        )
        return [_row_to_alert(row) for row in rows]

    async def count_filtered(self, *, state: str | None, rule: str | None) -> int:
        return await self._pool.fetchval(
            "SELECT count(*) FROM alerts WHERE ($1::text IS NULL OR state = $1) "
            "AND ($2::text IS NULL OR rule = $2)",
            state, rule,
        )

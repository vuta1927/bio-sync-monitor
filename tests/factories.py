"""Shared test data builders."""

from app.db.repositories.alert_repo import AlertRow
from app.db.repositories.queue_state_repo import PrevState
from app.rabbitmq.queue_sample import QueueSample
from app.rules.condition import Condition, make_key


def sample(
    vhost: str = "/",
    name: str = "demo",
    messages: int = 0,
    messages_ready: int = 0,
    messages_unacked: int = 0,
    consumers: int = 0,
    publish_total: int | None = None,
    is_dlq: bool = False,
) -> QueueSample:
    return QueueSample(
        vhost=vhost, name=name, messages=messages, messages_ready=messages_ready,
        messages_unacked=messages_unacked, consumers=consumers,
        publish_rate=0.0, deliver_rate=0.0, ack_rate=0.0,
        publish_total=publish_total, is_dlq=is_dlq,
    )


def prev_state(
    ts,
    messages: int = 0,
    messages_ready: int = 0,
    messages_unacked: int = 0,
    consumers: int = 0,
    publish_total: int | None = None,
    is_dlq: bool = True,
) -> PrevState:
    return PrevState(
        last_ts=ts, messages=messages, messages_ready=messages_ready,
        messages_unacked=messages_unacked, consumers=consumers,
        publish_total=publish_total, is_dlq=is_dlq,
    )


def condition(
    rule: str = "no_consumer_backlog",
    vhost: str = "/",
    queue: str = "demo",
    severity: str = "warning",
    annotations: dict | None = None,
    observed_at=None,
) -> Condition:
    return Condition(
        dedup_key=make_key(rule, vhost, queue), rule=rule, severity=severity,
        vhost=vhost, queue=queue, labels={"vhost": vhost, "queue": queue, "rule": rule},
        annotations=annotations or {}, observed_at=observed_at,
    )


class FakeAlertRepo:
    """In-memory stand-in for AlertRepo, matching its full method surface."""

    def __init__(self):
        self.rows: dict[int, AlertRow] = {}
        self._next_id = 1

    async def load_active(self) -> dict[str, AlertRow]:
        return {row.dedup_key: row for row in self.rows.values() if row.state != "resolved"}

    async def insert(self, row: AlertRow) -> int:
        row.id = self._next_id
        self.rows[row.id] = row
        self._next_id += 1
        return row.id

    async def update(self, row: AlertRow) -> None:
        self.rows[row.id] = row

    async def delete(self, alert_id: int) -> None:
        self.rows.pop(alert_id, None)

    async def touch_notified(self, alert_ids: list[int], now) -> None:
        for alert_id in alert_ids:
            row = self.rows.get(alert_id)
            if row:
                row.last_notified_at = now
                row.notify_count += 1

    async def firing_unnotified(self) -> list[AlertRow]:
        return [r for r in self.rows.values() if r.state == "firing" and r.last_notified_at is None]

    async def list_history(self, limit: int = 200) -> list[AlertRow]:
        return sorted(self.rows.values(), key=lambda r: r.first_seen, reverse=True)[:limit]

    def _filtered(self, state: str | None, rule: str | None) -> list[AlertRow]:
        rows = self.rows.values()
        if state is not None:
            rows = [r for r in rows if r.state == state]
        if rule is not None:
            rows = [r for r in rows if r.rule == rule]
        return sorted(rows, key=lambda r: r.first_seen, reverse=True)

    async def list_filtered(
        self, *, state: str | None, rule: str | None, limit: int, offset: int
    ) -> list[AlertRow]:
        return self._filtered(state, rule)[offset : offset + limit]

    async def count_filtered(self, *, state: str | None, rule: str | None) -> int:
        return len(self._filtered(state, rule))

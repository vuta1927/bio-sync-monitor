"""Normalized per-queue sample mapped defensively from the Management API payload."""

from dataclasses import dataclass
from typing import Any


@dataclass(frozen=True)
class QueueSample:
    vhost: str
    name: str
    messages: int
    messages_ready: int
    messages_unacked: int
    consumers: int
    publish_rate: float
    deliver_rate: float
    ack_rate: float
    publish_total: int | None  # cumulative message_stats.publish; None if no traffic yet
    is_dlq: bool = False


def _as_int(value: Any, default: int = 0) -> int:
    # RabbitMQ emits explicit nulls for queues on down/unsynced nodes —
    # one malformed queue must not abort the whole poll cycle
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


def _as_float(value: Any, default: float = 0.0) -> float:
    try:
        return float(value)
    except (TypeError, ValueError):
        return default


def from_api(raw: dict[str, Any]) -> QueueSample:
    # message_stats is absent on queues with no traffic since node start
    stats = raw.get("message_stats") or {}

    def rate(key: str) -> float:
        return _as_float((stats.get(key) or {}).get("rate", 0.0))

    publish = stats.get("publish")
    return QueueSample(
        vhost=raw.get("vhost", ""),
        name=raw.get("name", ""),
        messages=_as_int(raw.get("messages")),
        messages_ready=_as_int(raw.get("messages_ready")),
        messages_unacked=_as_int(raw.get("messages_unacknowledged")),
        consumers=_as_int(raw.get("consumers")),
        publish_rate=rate("publish_details"),
        deliver_rate=rate("deliver_get_details"),
        ack_rate=rate("ack_details"),
        publish_total=None if publish is None else _as_int(publish),
    )

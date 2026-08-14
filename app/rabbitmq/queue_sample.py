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


def from_api(raw: dict[str, Any]) -> QueueSample:
    # message_stats is absent on queues with no traffic since node start
    stats = raw.get("message_stats") or {}

    def rate(key: str) -> float:
        return float((stats.get(key) or {}).get("rate", 0.0))

    return QueueSample(
        vhost=raw.get("vhost", ""),
        name=raw.get("name", ""),
        messages=int(raw.get("messages", 0)),
        messages_ready=int(raw.get("messages_ready", 0)),
        messages_unacked=int(raw.get("messages_unacknowledged", 0)),
        consumers=int(raw.get("consumers", 0)),
        publish_rate=rate("publish_details"),
        deliver_rate=rate("deliver_get_details"),
        ack_rate=rate("ack_details"),
        publish_total=stats.get("publish"),
    )

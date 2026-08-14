"""Shared test data builders."""

from app.db.repositories.queue_state_repo import PrevState
from app.rabbitmq.queue_sample import QueueSample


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

"""high_backlog (optional, default OFF): too many ready messages regardless of
consumer count. Reuses the same state-alert lifecycle as no_consumer_backlog."""

from collections.abc import Callable
from datetime import datetime

from app.rabbitmq.queue_sample import QueueSample
from app.rules.condition import Condition, RuleParams, make_key

RULE_NAME = "high_backlog"


def evaluate(
    samples: list[QueueSample],
    params_for: Callable[[QueueSample], RuleParams | None],
    observed_at: datetime,
) -> list[Condition]:
    conditions = []
    for sample in samples:
        if sample.is_dlq:
            continue
        params = params_for(sample)
        if params is None:
            continue
        threshold = params.thresholds.get("threshold", 5000)
        if sample.messages_ready > threshold:
            conditions.append(
                Condition(
                    dedup_key=make_key(RULE_NAME, sample.vhost, sample.name),
                    rule=RULE_NAME,
                    severity="warning",
                    vhost=sample.vhost,
                    queue=sample.name,
                    labels={"vhost": sample.vhost, "queue": sample.name, "rule": RULE_NAME},
                    annotations={
                        "messages_ready": sample.messages_ready,
                        "threshold": threshold,
                        "for_minutes": params.thresholds.get("for_minutes"),
                        "override_applied": params.override_applied,
                    },
                    observed_at=observed_at,
                )
            )
    return conditions

"""no_consumer_backlog: messages waiting but nothing is consuming them.

DLQ queues are excluded by design — a DLQ having zero consumers is normal,
not an incident, and would otherwise be permanent noise.
"""

from collections.abc import Callable
from datetime import datetime

from app.rabbitmq.queue_sample import QueueSample
from app.rules.condition import Condition, RuleParams, make_key

RULE_NAME = "no_consumer_backlog"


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
        if params is None:  # alerts disabled for this queue via override
            continue
        min_ready = params.thresholds.get("min_ready", 1)
        if sample.consumers == 0 and sample.messages_ready >= min_ready:
            conditions.append(
                Condition(
                    dedup_key=make_key(RULE_NAME, sample.vhost, sample.name),
                    rule=RULE_NAME,
                    severity="critical",
                    vhost=sample.vhost,
                    queue=sample.name,
                    labels={"vhost": sample.vhost, "queue": sample.name, "rule": RULE_NAME},
                    annotations={
                        "messages_ready": sample.messages_ready,
                        "messages": sample.messages,
                        "consumers": sample.consumers,
                        "for_minutes": params.thresholds.get("for_minutes"),
                        "override_applied": params.override_applied,
                    },
                    observed_at=observed_at,
                )
            )
    return conditions

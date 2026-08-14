"""dlq_growth: detect new arrivals into a DLQ since the previous poll.

Primary signal is the cumulative message_stats.publish counter (immune to an
operator draining/replaying the DLQ between polls); depth delta is a fallback
only when the counter is unavailable on either side. See the decision table
in plans/260814-1051-rabbitmq-cloud-queue-monitor/phase-03-*.md.
"""

import logging
from collections.abc import Callable
from datetime import datetime

from app.db.repositories.queue_state_repo import PrevState, StateKey
from app.rabbitmq.queue_sample import QueueSample
from app.rules.condition import Condition, DlqEvent, RuleParams, make_key

logger = logging.getLogger("app.rules.dlq_growth")

RULE_NAME = "dlq_growth"


def _detect_delta(sample: QueueSample, prev: PrevState) -> tuple[int, str] | None:
    if prev.publish_total is not None and sample.publish_total is not None:
        if sample.publish_total > prev.publish_total:
            return sample.publish_total - prev.publish_total, "publish_counter"
        if sample.publish_total < prev.publish_total:
            logger.info(
                "dlq publish counter reset on %s/%s (%s -> %s); re-baselining, no event",
                sample.vhost, sample.name, prev.publish_total, sample.publish_total,
            )
        return None  # equal, or reset — no event either way
    # fallback: at least one side has no message_stats.publish
    depth_delta = sample.messages - prev.messages
    return (depth_delta, "depth_delta") if depth_delta > 0 else None


def evaluate(
    samples: list[QueueSample],
    previous: dict[StateKey, PrevState],
    params_for: Callable[[QueueSample], RuleParams | None],
    observed_at: datetime,
) -> tuple[list[Condition], list[DlqEvent]]:
    conditions: list[Condition] = []
    events: list[DlqEvent] = []
    for sample in samples:
        if not sample.is_dlq:
            continue
        params = params_for(sample)
        if params is None:
            continue
        prev = previous.get((sample.vhost, sample.name))
        if prev is None:  # first sighting: baseline only, never an event
            continue
        detected = _detect_delta(sample, prev)
        if detected is None:
            continue
        delta, method = detected
        min_delta = params.thresholds.get("min_delta", 1)
        if delta < min_delta:
            continue
        events.append(
            DlqEvent(
                ts=observed_at, vhost=sample.vhost, queue=sample.name,
                delta=delta, total_messages=sample.messages, detect_method=method,
            )
        )
        conditions.append(
            Condition(
                dedup_key=make_key(RULE_NAME, sample.vhost, sample.name),
                rule=RULE_NAME,
                severity="warning",
                vhost=sample.vhost,
                queue=sample.name,
                labels={"vhost": sample.vhost, "queue": sample.name, "rule": RULE_NAME},
                annotations={
                    "delta": delta,
                    "total_messages": sample.messages,
                    "method": method,
                    "override_applied": params.override_applied,
                },
                observed_at=observed_at,
            )
        )
    return conditions, events

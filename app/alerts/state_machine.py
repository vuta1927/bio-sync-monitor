"""Alert lifecycle state machine: pending -> firing -> resolved.

Frozen evaluations (poll failed) skip the resolution pass entirely: stale or
absent samples must never be read as "recovered" (contract from phase 03).

Grace period for state-rule resolution is expressed in the schema only as a
last_seen timestamp (no missed-cycle counter column), so `alert_resolve_grace_cycles`
is converted to elapsed time via the current poll interval — adapts automatically
if the interval changes, and needs no extra migration.
"""

import logging
from datetime import datetime

from app.alerts.notification import Notification
from app.alerts.rule_spec import specs_for
from app.config.runtime_model import RuntimeConfig
from app.db.repositories.alert_repo import AlertRepo, AlertRow
from app.rules.condition import Condition

logger = logging.getLogger("app.alerts.state_machine")


async def reconcile(
    conditions: list[Condition],
    frozen: bool,
    now: datetime,
    cfg: RuntimeConfig,
    in_scope_keys: frozenset[str],
    repo: AlertRepo,
) -> list[Notification]:
    specs = specs_for(cfg)
    active = await repo.load_active()
    by_key = {condition.dedup_key: condition for condition in conditions}
    notifications: list[Notification] = []

    for key, condition in by_key.items():
        spec = specs.get(condition.rule)
        if spec is None:  # unknown/disabled rule surfaced a condition — ignore defensively
            continue
        existing = active.get(key)
        for_seconds = _effective_for_seconds(condition, spec)

        if existing is None:
            row = _new_alert_row(condition, spec, now)
            if spec.kind == "event" or for_seconds <= 0:
                row.state, row.started_at = "firing", now
                row.id = await repo.insert(row)
                notifications.append(Notification("firing", row))
            else:
                row.id = await repo.insert(row)  # state="pending" from _new_alert_row
            continue

        existing.last_seen = now
        existing.annotations = condition.annotations

        if existing.state == "pending":
            elapsed = (now - existing.first_seen).total_seconds()
            if elapsed >= for_seconds:
                existing.state, existing.started_at = "firing", now
                await repo.update(existing)
                notifications.append(Notification("firing", existing))
            else:
                await repo.update(existing)
            continue

        # existing.state == "firing": accumulate (event alerts) and maybe repeat
        if spec.kind == "event":
            existing.event_total += int(condition.annotations.get("delta", 0))
        due_repeat = (
            existing.last_notified_at is not None
            and (now - existing.last_notified_at).total_seconds()
            >= cfg.alert_repeat_interval_minutes * 60
        )
        await repo.update(existing)
        if due_repeat:
            notifications.append(Notification("repeat", existing))

    if frozen:
        return notifications

    for key, existing in active.items():
        if key in by_key:
            continue  # handled above
        spec = specs.get(existing.rule)
        if spec is None:
            continue

        if existing.state == "pending":
            # never notified ⇒ never mention, regardless of why it disappeared
            await repo.delete(existing.id)
            continue

        # existing.state == "firing" from here
        if key not in in_scope_keys:
            # out of scope (patterns changed / override disabled / queue gone):
            # resolve SILENTLY — a config edit must never page anyone.
            existing.state, existing.resolved_at = "resolved", now
            await repo.update(existing)
            continue

        if spec.kind == "event":
            quiet_for = (now - existing.last_seen).total_seconds()
            if quiet_for < spec.resolve_after_seconds:
                continue  # still within the quiet window, stays firing
        else:
            grace_seconds = cfg.alert_resolve_grace_cycles * cfg.poll_interval_seconds
            if (now - existing.last_seen).total_seconds() < grace_seconds:
                continue  # not enough consecutive missed cycles yet

        existing.state, existing.resolved_at = "resolved", now
        await repo.update(existing)
        if cfg.alert_send_resolved and spec.send_resolved:
            notifications.append(Notification("resolved", existing))

    return notifications


def _effective_for_seconds(condition: Condition, spec) -> int:
    # per-queue override (phase 03) arrives as an annotation and beats the global spec
    per_queue_minutes = condition.annotations.get("for_minutes")
    if per_queue_minutes is not None:
        return int(per_queue_minutes) * 60
    return spec.for_seconds


def _new_alert_row(condition: Condition, spec, now: datetime) -> AlertRow:
    initial_total = int(condition.annotations.get("delta", 0)) if spec.kind == "event" else 0
    return AlertRow(
        id=None, dedup_key=condition.dedup_key, rule=condition.rule,
        vhost=condition.vhost, queue=condition.queue, state="pending",
        severity=condition.severity, first_seen=now, started_at=None, last_seen=now,
        resolved_at=None, last_notified_at=None, notify_count=0,
        event_total=initial_total, labels=condition.labels, annotations=condition.annotations,
    )

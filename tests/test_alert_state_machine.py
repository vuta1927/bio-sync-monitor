"""Alert state machine: pending->firing->resolved, event vs state lifecycles,
freeze contract, silent out-of-scope resolution, per-queue for_minutes."""

from datetime import UTC, datetime, timedelta

from app.alerts.state_machine import reconcile
from app.config.runtime_model import RuntimeConfig
from tests.factories import FakeAlertRepo, condition

T0 = datetime(2026, 1, 1, tzinfo=UTC)


def cfg(**overrides) -> RuntimeConfig:
    return RuntimeConfig(**overrides)


async def test_pending_then_firing_at_exactly_for_duration():
    repo = FakeAlertRepo()
    c = cfg(rule_no_consumer_for_minutes=10)
    cond = condition(annotations={"messages_ready": 5, "consumers": 0})
    scope = frozenset([cond.dedup_key])

    notes1 = await reconcile([cond], False, T0, c, scope, repo)
    assert notes1 == []
    row = next(iter(repo.rows.values()))
    assert row.state == "pending"

    # not yet elapsed
    notes2 = await reconcile([cond], False, T0 + timedelta(minutes=5), c, scope, repo)
    assert notes2 == []
    assert repo.rows[row.id].state == "pending"

    # elapsed >= for_minutes ⇒ firing + one notification
    notes3 = await reconcile([cond], False, T0 + timedelta(minutes=10), c, scope, repo)
    assert len(notes3) == 1
    assert notes3[0].kind == "firing"
    assert repo.rows[row.id].state == "firing"


async def test_pending_disappearing_produces_no_notification():
    repo = FakeAlertRepo()
    c = cfg(rule_no_consumer_for_minutes=10)
    cond = condition()
    scope = frozenset([cond.dedup_key])

    await reconcile([cond], False, T0, c, scope, repo)
    assert len(repo.rows) == 1

    # condition vanishes before reaching `for` ⇒ delete, never mention
    notes = await reconcile([], False, T0 + timedelta(minutes=2), c, scope, repo)
    assert notes == []
    assert repo.rows == {}


async def test_firing_repeats_only_after_repeat_interval():
    repo = FakeAlertRepo()
    c = cfg(alert_repeat_interval_minutes=240)
    cond = condition(annotations={"for_minutes": 0})  # immediate firing; not the point here
    scope = frozenset([cond.dedup_key])

    notes = await reconcile([cond], False, T0, c, scope, repo)
    assert notes[0].kind == "firing"
    row_id = notes[0].alert.id
    repo.rows[row_id].last_notified_at = T0  # simulate dispatcher having sent it

    # well within repeat interval ⇒ no repeat
    notes2 = await reconcile([cond], False, T0 + timedelta(hours=1), c, scope, repo)
    assert notes2 == []

    # past repeat interval ⇒ exactly one repeat
    notes3 = await reconcile([cond], False, T0 + timedelta(hours=5), c, scope, repo)
    assert len(notes3) == 1
    assert notes3[0].kind == "repeat"


async def test_resolved_after_grace_period():
    repo = FakeAlertRepo()
    c = cfg(alert_resolve_grace_cycles=1, poll_interval_seconds=30)
    cond = condition(annotations={"for_minutes": 0})
    scope = frozenset([cond.dedup_key])

    await reconcile([cond], False, T0, c, scope, repo)
    row = next(iter(repo.rows.values()))
    assert row.state == "firing"

    # missing, grace = 1 cycle * 30s = 30s ⇒ resolved with notification
    notes = await reconcile([], False, T0 + timedelta(seconds=31), c, scope, repo)
    assert len(notes) == 1
    assert notes[0].kind == "resolved"
    assert repo.rows[row.id].state == "resolved"
    assert repo.rows[row.id].resolved_at is not None


async def test_frozen_skips_resolution_entirely():
    repo = FakeAlertRepo()
    c = cfg()
    cond = condition(annotations={"for_minutes": 0})
    scope = frozenset([cond.dedup_key])

    await reconcile([cond], False, T0, c, scope, repo)
    row = next(iter(repo.rows.values()))
    assert row.state == "firing"

    # condition absent AND frozen ⇒ must NOT resolve (stale data, not recovery)
    notes = await reconcile([], True, T0 + timedelta(hours=10), c, scope, repo)
    assert notes == []
    assert repo.rows[row.id].state == "firing"


async def test_event_alert_fires_immediately_accumulates_then_resolves_silently():
    repo = FakeAlertRepo()
    c = cfg(dlq_resolve_after_minutes=30)
    cond1 = condition(rule="dlq_growth", queue="dlq", annotations={"delta": 3, "total_messages": 3})
    scope = frozenset([cond1.dedup_key])

    notes1 = await reconcile([cond1], False, T0, c, scope, repo)
    assert len(notes1) == 1 and notes1[0].kind == "firing"
    row = next(iter(repo.rows.values()))
    assert row.event_total == 3

    # second burst: accumulates, no new message until repeat interval (default 240m)
    cond2 = condition(rule="dlq_growth", queue="dlq", annotations={"delta": 5, "total_messages": 8})
    notes2 = await reconcile([cond2], False, T0 + timedelta(minutes=5), c, scope, repo)
    assert notes2 == []
    assert repo.rows[row.id].event_total == 8

    # quiet for dlq_resolve_after_minutes ⇒ resolved SILENTLY (never notifies resolved)
    notes3 = await reconcile([], False, T0 + timedelta(minutes=5 + 31), c, scope, repo)
    assert notes3 == []
    assert repo.rows[row.id].state == "resolved"


async def test_restart_reload_does_not_duplicate_firing_notification():
    repo = FakeAlertRepo()
    c = cfg()
    cond = condition(annotations={"for_minutes": 0})
    scope = frozenset([cond.dedup_key])

    notes1 = await reconcile([cond], False, T0, c, scope, repo)
    assert len(notes1) == 1  # fired once

    # "restart": condition still true next cycle, alert already firing, not yet
    # notified in this fake repo's last_notified_at (dispatcher hasn't run) —
    # reconcile itself must not re-emit a firing notification for the same alert
    notes2 = await reconcile([cond], False, T0 + timedelta(seconds=30), c, scope, repo)
    assert notes2 == []  # no duplicate; repeat-interval also not elapsed


async def test_out_of_scope_alert_resolves_silently():
    repo = FakeAlertRepo()
    c = cfg()
    cond = condition(queue="ops.heartbeat", annotations={"for_minutes": 0})
    scope = frozenset([cond.dedup_key])

    await reconcile([cond], False, T0, c, scope, repo)
    row = next(iter(repo.rows.values()))
    assert row.state == "firing"

    # queue no longer in scope (override disabled it / pattern changed) ⇒ silent resolve
    notes = await reconcile([], False, T0 + timedelta(hours=1), c, frozenset(), repo)
    assert notes == []  # NO notification despite being resolved
    assert repo.rows[row.id].state == "resolved"


async def test_per_queue_for_minutes_override_beats_global():
    repo = FakeAlertRepo()
    c = cfg(rule_no_consumer_for_minutes=10)  # global: 10 minutes
    cond = condition(queue="etc.transaction.sync", annotations={"for_minutes": 2})
    scope = frozenset([cond.dedup_key])

    await reconcile([cond], False, T0, c, scope, repo)
    row = next(iter(repo.rows.values()))
    assert row.state == "pending"

    # 2 minutes elapsed: override says fire now, global (10m) would not have
    notes = await reconcile([cond], False, T0 + timedelta(minutes=2), c, scope, repo)
    assert len(notes) == 1
    assert notes[0].kind == "firing"


async def test_scope_check_does_not_apply_to_pending_alerts():
    """A pending alert (never notified) that goes out of scope is DELETED, not
    resolved-with-notification — same as any other pending disappearance."""
    repo = FakeAlertRepo()
    c = cfg(rule_no_consumer_for_minutes=10)
    cond = condition()

    await reconcile([cond], False, T0, c, frozenset([cond.dedup_key]), repo)
    assert next(iter(repo.rows.values())).state == "pending"

    # goes out of scope while still pending
    notes = await reconcile([], False, T0 + timedelta(minutes=1), c, frozenset(), repo)
    assert notes == []
    assert repo.rows == {}

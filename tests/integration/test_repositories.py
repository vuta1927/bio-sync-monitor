"""Integration tests: repositories perform real inserts/reads against Postgres."""

from datetime import UTC, datetime

import pytest

from app.config.runtime_model import RuntimeConfig
from app.db.repositories.alert_repo import AlertRepo, AlertRow
from app.db.repositories.config_repo import ConfigRepo
from app.db.repositories.dlq_event_repo import DlqEventRepo
from app.rules.condition import make_key


@pytest.mark.integration
async def test_alert_repo_insert_and_load(db_pool):
    """AlertRepo should persist and reload alerts correctly."""
    repo = AlertRepo(db_pool)

    now = datetime.now(UTC)
    row = AlertRow(
        id=None,
        dedup_key=make_key("no_consumer_backlog", "/", "test_queue"),
        rule="no_consumer_backlog",
        vhost="/",
        queue="test_queue",
        state="firing",
        severity="warning",
        first_seen=now,
        started_at=now,
        last_seen=now,
        resolved_at=None,
        last_notified_at=None,
        notify_count=0,
        event_total=0,
        labels={"vhost": "/", "queue": "test_queue"},
        annotations={},
    )

    # Insert
    alert_id = await repo.insert(row)
    assert alert_id is not None and alert_id > 0

    # Load active alerts
    active = await repo.load_active()
    assert row.dedup_key in active
    loaded = active[row.dedup_key]
    assert loaded.state == "firing"
    assert loaded.queue == "test_queue"


@pytest.mark.integration
async def test_alert_repo_touch_notified(db_pool):
    """AlertRepo.touch_notified should update last_notified_at and notify_count."""
    repo = AlertRepo(db_pool)

    now = datetime.now(UTC)
    row = AlertRow(
        id=None,
        dedup_key=make_key("no_consumer_backlog", "/", "q1"),
        rule="no_consumer_backlog",
        vhost="/",
        queue="q1",
        state="firing",
        severity="warning",
        first_seen=now,
        started_at=now,
        last_seen=now,
        resolved_at=None,
        last_notified_at=None,
        notify_count=0,
        event_total=0,
        labels={},
        annotations={},
    )

    alert_id = await repo.insert(row)

    # Touch notified
    touch_time = datetime.now(UTC)
    await repo.touch_notified([alert_id], touch_time)

    # Verify
    active = await repo.load_active()
    updated = active[row.dedup_key]
    assert updated.last_notified_at is not None
    assert updated.notify_count == 1


@pytest.mark.integration
async def test_config_repo_save_and_load(db_pool):
    """ConfigRepo should persist and reload config correctly."""
    repo = ConfigRepo(db_pool)

    runtime = RuntimeConfig(
        poll_interval_seconds=45,
        telegram_enabled=True,
        telegram_chat_id="test_chat_id",
    )

    # Save: first seed if absent, then save
    await repo.seed_if_absent(runtime.model_dump())

    # Now save with expected_version=1 (after seed creates v1)
    new_version = await repo.save(
        runtime.model_dump(), expected_version=1, updated_by="test"
    )
    assert new_version == 2

    # Load
    loaded_data = await repo.load()
    assert loaded_data is not None
    import json
    raw_data = loaded_data["data"]
    data = json.loads(raw_data) if isinstance(raw_data, str) else raw_data
    loaded_runtime = RuntimeConfig.model_validate(data)
    assert loaded_runtime.poll_interval_seconds == 45
    assert loaded_runtime.telegram_chat_id == "test_chat_id"
    assert loaded_data["version"] == 2  # incremented


@pytest.mark.integration
async def test_dlq_event_repo_insert_and_increment(db_pool):
    """DlqEventRepo should track delta across multiple events."""
    from app.rules.condition import DlqEvent
    repo = DlqEventRepo(db_pool)

    # Insert first event: 2 messages to dlq
    now = datetime.now(UTC)
    event1 = DlqEvent(
        ts=now, vhost="/", queue="test.dlq", delta=2,
        total_messages=2, detect_method="depth_delta"
    )
    await repo.insert_batch([event1])

    # Verify: one row, delta=2
    rows = await repo.list_recent(limit=10)
    assert len(rows) >= 1
    row = next((r for r in rows if r["queue"] == "test.dlq"), None)
    assert row is not None
    assert row["delta"] == 2
    assert row["total_messages"] == 2

    # Insert second event: 1 more message
    event2 = DlqEvent(
        ts=now, vhost="/", queue="test.dlq", delta=1,
        total_messages=3, detect_method="depth_delta"
    )
    await repo.insert_batch([event2])

    # Verify: now two separate rows (events are append-only)
    rows = await repo.list_recent(limit=10)
    dlq_events = [r for r in rows if r["queue"] == "test.dlq"]
    assert len(dlq_events) >= 2  # at least 2 events for this queue

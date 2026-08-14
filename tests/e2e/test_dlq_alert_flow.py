"""E2E test: DLQ event tracking and alert flow."""

from datetime import UTC, datetime

import pytest

from app.alerts.notification import Notification
from app.db.repositories.alert_repo import AlertRepo, AlertRow
from app.db.repositories.dlq_event_repo import DlqEventRepo
from app.rules.condition import DlqEvent, make_key


@pytest.mark.e2e
async def test_dlq_event_insertion_and_retrieval(db_pool):
    """E2E: DLQ events are correctly inserted and retrieved."""
    repo = DlqEventRepo(db_pool)

    # Insert DLQ event
    now = datetime.now(UTC)
    event = DlqEvent(
        ts=now,
        vhost="/",
        queue="test.dlq",
        delta=5,
        total_messages=5,
        detect_method="depth_delta",
    )
    await repo.insert_batch([event])

    # Retrieve and verify
    events = await repo.list_recent(limit=10)
    dlq_events = [e for e in events if e["queue"] == "test.dlq"]
    assert len(dlq_events) >= 1
    assert dlq_events[0]["delta"] == 5


@pytest.mark.e2e
async def test_dlq_alert_dispatch(db_pool, e2e_dispatcher, e2e_fake_channel):
    """E2E: DLQ alerts are dispatched successfully."""
    alert_repo = AlertRepo(db_pool)

    # Create a DLQ alert
    alert_row = AlertRow(
        id=None,
        dedup_key=make_key("dlq_growth", "/", "test.dlq"),
        rule="dlq_growth",
        vhost="/",
        queue="test.dlq",
        state="firing",
        severity="warning",
        first_seen=datetime.now(UTC),
        started_at=datetime.now(UTC),
        last_seen=datetime.now(UTC),
        resolved_at=None,
        last_notified_at=None,
        notify_count=0,
        event_total=5,
        labels={},
        annotations={"messages": "5"},
    )
    await alert_repo.insert(alert_row)

    # Dispatch
    notification = Notification("firing", alert_row)
    await e2e_dispatcher.enqueue([notification])
    await e2e_dispatcher._maybe_flush(force=True)

    # Verify
    assert len(e2e_fake_channel.sent_texts) > 0
    assert "test.dlq" in e2e_fake_channel.sent_texts[0]

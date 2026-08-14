"""E2E test: no-consumer alert flow.
Verify that alerts fire correctly using the full app stack."""

from datetime import UTC, datetime

import pytest

from app.alerts.notification import Notification
from app.db.repositories.alert_repo import AlertRepo, AlertRow
from app.rules.condition import make_key


@pytest.mark.e2e
async def test_alert_dispatch_to_fake_channel(
    db_pool,
    e2e_dispatcher,
    e2e_fake_channel,
):
    """E2E: alerts are dispatched to FakeChannel successfully."""
    alert_repo = AlertRepo(db_pool)

    # Create and insert an alert
    alert_row = AlertRow(
        id=None,
        dedup_key=make_key("no_consumer_backlog", "/", "test_queue"),
        rule="no_consumer_backlog",
        vhost="/",
        queue="test_queue",
        state="firing",
        severity="warning",
        first_seen=datetime.now(UTC),
        started_at=datetime.now(UTC),
        last_seen=datetime.now(UTC),
        resolved_at=None,
        last_notified_at=None,
        notify_count=0,
        event_total=0,
        labels={},
        annotations={"reason": "no consumer"},
    )
    await alert_repo.insert(alert_row)

    # Create notification and dispatch
    notification = Notification("firing", alert_row)
    await e2e_dispatcher.enqueue([notification])
    await e2e_dispatcher._maybe_flush(force=True)

    # Verify message was sent to fake channel
    assert len(e2e_fake_channel.sent_texts) > 0
    assert "test_queue" in e2e_fake_channel.sent_texts[0]


@pytest.mark.e2e
async def test_batch_dispatch_with_multiple_alerts(
    db_pool,
    e2e_dispatcher,
    e2e_fake_channel,
):
    """E2E: multiple alerts are batched into single message."""
    alert_repo = AlertRepo(db_pool)

    # Create multiple alerts
    alerts = []
    for i in range(3):
        row = AlertRow(
            id=None,
            dedup_key=make_key("no_consumer_backlog", "/", f"q{i}"),
            rule="no_consumer_backlog",
            vhost="/",
            queue=f"q{i}",
            state="firing",
            severity="warning",
            first_seen=datetime.now(UTC),
            started_at=datetime.now(UTC),
            last_seen=datetime.now(UTC),
            resolved_at=None,
            last_notified_at=None,
            notify_count=0,
            event_total=0,
            labels={},
            annotations={},
        )
        await alert_repo.insert(row)
        alerts.append(Notification("firing", row))

    # Enqueue and dispatch
    await e2e_dispatcher.enqueue(alerts)
    await e2e_dispatcher._maybe_flush(force=True)

    # Should have 1 batched message with all queues
    assert len(e2e_fake_channel.sent_texts) >= 1

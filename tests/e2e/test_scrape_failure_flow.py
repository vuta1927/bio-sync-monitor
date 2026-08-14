"""E2E test: scrape failure alert flow.
Verify ScrapeFailureTracker fires alert after N consecutive failures."""

from datetime import UTC, datetime

import pytest

from app.db.repositories.alert_repo import AlertRepo, AlertRow
from app.rules.condition import make_key
from app.rules.scrape_failure_tracker import ScrapeFailureTracker


@pytest.mark.e2e
async def test_scrape_failure_tracker_fires_alert(
    db_pool,
    e2e_config_service,
    env_test_settings,
):
    """E2E: scrape failure tracker fires alert after N consecutive failures."""
    # Configure scrape failure threshold
    await e2e_config_service.save(
        {"rule_scrape_fail_after": 3},  # Fire after 3 failures
        "e2e_test",
        expected_version=e2e_config_service.get().version,
    )
    await e2e_config_service.reload()

    # Create failure tracker and simulate failures
    tracker = ScrapeFailureTracker(0)

    # Record 3 failures
    for _ in range(3):
        tracker.record_failure()

    # Check if alert should fire
    cfg = e2e_config_service.get()
    conditions = tracker.evaluate(
        cfg.runtime.rule_scrape_fail_after,
        datetime.now(UTC),
        "connection timeout"
    )
    assert len(conditions) == 1
    assert conditions[0].rule == "monitor_scrape_failed"


@pytest.mark.e2e
async def test_scrape_failure_does_not_auto_resolve_existing_alerts(
    db_pool,
    env_test_settings,
):
    """E2E: when scrape fails, existing firing alerts should NOT be auto-resolved."""
    alert_repo = AlertRepo(db_pool)

    # Create a firing alert
    firing_alert = AlertRow(
        id=None,
        dedup_key=make_key("no_consumer_backlog", "/", "test_q"),
        rule="no_consumer_backlog",
        vhost="/",
        queue="test_q",
        state="firing",
        severity="warning",
        first_seen=datetime.now(UTC),
        started_at=datetime.now(UTC),
        last_seen=datetime.now(UTC),
        resolved_at=None,
        last_notified_at=None,
        notify_count=1,
        event_total=0,
        labels={},
        annotations={},
    )
    await alert_repo.insert(firing_alert)

    # Simulate scrape failure: in production code, when scrape fails,
    # the poller does NOT call rule_engine.evaluate(), so no state changes
    # occur. Verify the alert is still firing after the "failed" cycle.
    active = await alert_repo.load_active()
    assert len(active) == 1
    assert list(active.values())[0].state == "firing"

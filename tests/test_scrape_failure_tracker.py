"""scrape_failure_tracker: threshold boundary + reset on success."""

from datetime import UTC, datetime

from app.rules.scrape_failure_tracker import ScrapeFailureTracker

NOW = datetime.now(UTC)


def test_below_threshold_no_condition():
    tracker = ScrapeFailureTracker()
    for _ in range(2):
        tracker.record_failure()
    assert tracker.evaluate(threshold=3, observed_at=NOW, last_error="boom") == []


def test_at_threshold_fires():
    tracker = ScrapeFailureTracker()
    for _ in range(3):
        tracker.record_failure()
    conditions = tracker.evaluate(threshold=3, observed_at=NOW, last_error="boom")
    assert len(conditions) == 1
    assert conditions[0].annotations["consecutive"] == 3


def test_success_resets_counter():
    tracker = ScrapeFailureTracker()
    for _ in range(5):
        tracker.record_failure()
    tracker.record_success()
    assert tracker.evaluate(threshold=1, observed_at=NOW, last_error=None) == []


def test_seeded_counter_survives_restart():
    tracker = ScrapeFailureTracker(consecutive=4)
    conditions = tracker.evaluate(threshold=3, observed_at=NOW, last_error="still down")
    assert len(conditions) == 1
    assert conditions[0].annotations["consecutive"] == 4


def test_last_error_truncated():
    tracker = ScrapeFailureTracker(consecutive=1)
    conditions = tracker.evaluate(threshold=1, observed_at=NOW, last_error="x" * 1000)
    assert len(conditions[0].annotations["last_error"]) == 500

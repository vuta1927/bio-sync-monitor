"""message_formatter: grouping, HTML escaping, 4096-char split."""

from datetime import UTC, datetime

from app.alerts.message_formatter import TELEGRAM_MAX_CHARS, render
from app.alerts.notification import Notification
from app.db.repositories.alert_repo import AlertRow

NOW = datetime(2026, 8, 14, 3, 49, tzinfo=UTC)  # 10:49 +07


def alert_row(
    rule="no_consumer_backlog", queue="demo", state="firing", vhost="/",
    annotations=None, event_total=0, first_seen=NOW, started_at=NOW,
) -> AlertRow:
    return AlertRow(
        id=1, dedup_key=f"{rule}:{vhost}:{queue}", rule=rule, vhost=vhost, queue=queue,
        state=state, severity="warning", first_seen=first_seen, started_at=started_at,
        last_seen=NOW, resolved_at=None, last_notified_at=None, notify_count=0,
        event_total=event_total, labels={}, annotations=annotations or {},
    )


def test_firing_batch_groups_by_rule_and_matches_header_shape():
    notes = [
        Notification("firing", alert_row(queue="etc.transaction.sync",
                     annotations={"messages_ready": 847, "consumers": 0})),
        Notification("firing", alert_row(queue="etc.container-gate.sync",
                     annotations={"messages_ready": 213, "consumers": 0})),
    ]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert len(texts) == 1
    text = texts[0]
    assert "🚨" in text and "2 cảnh báo" in text
    assert "10:49 14/08" in text
    assert "Không có consumer" in text
    assert "etc.transaction.sync" in text
    assert "847 msg chờ" in text
    assert "Nhắc lại sau 4h" in text


def test_resolved_batch_uses_check_emoji_and_no_repeat_footer():
    notes = [Notification("resolved", alert_row(state="resolved"))]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert "✅" in texts[0]
    assert "đã xử lý" in texts[0]
    assert "Nhắc lại" not in texts[0]


def test_firing_and_resolved_render_as_separate_blocks():
    notes = [
        Notification("firing", alert_row(queue="a")),
        Notification("resolved", alert_row(queue="b", state="resolved")),
    ]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert len(texts) == 1
    assert "🚨" in texts[0] and "✅" in texts[0]


def test_repeat_notification_marked_distinctly():
    notes = [Notification("repeat", alert_row())]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert "(nhắc lại)" in texts[0]


def test_dlq_growth_line_shows_delta_and_total():
    notes = [Notification("firing", alert_row(
        rule="dlq_growth", queue="orders.dlq",
        annotations={"total_messages": 14}, event_total=3,
    ))]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert "+3 msg (tổng 14)" in texts[0]


def test_scrape_failed_line_shows_consecutive_and_error():
    notes = [Notification("firing", alert_row(
        rule="monitor_scrape_failed", queue="cluster",
        annotations={"consecutive": 5, "last_error": "ConnectError: refused"},
    ))]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert "5 lần lỗi liên tiếp" in texts[0]
    assert "ConnectError" in texts[0]


def test_html_special_chars_escaped():
    notes = [Notification("firing", alert_row(queue="orders<script>alert(1)</script>"))]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert "<script>" not in texts[0]
    assert "&lt;script&gt;" in texts[0]


def test_long_batch_splits_at_4096_chars():
    notes = [
        Notification("firing", alert_row(queue=f"queue-{i}",
                     annotations={"messages_ready": i, "consumers": 0}))
        for i in range(300)
    ]
    texts = render(notes, NOW, repeat_interval_minutes=240)
    assert len(texts) > 1
    for text in texts:
        assert len(text) <= TELEGRAM_MAX_CHARS


def test_grouping_order_is_stable_across_calls():
    notes = [
        Notification("firing", alert_row(
            rule="dlq_growth", queue="d1", annotations={"total_messages": 1}
        )),
        Notification("firing", alert_row(
            queue="q1", annotations={"messages_ready": 1, "consumers": 0}
        )),
        Notification("firing", alert_row(
            rule="dlq_growth", queue="d2", annotations={"total_messages": 2}
        )),
    ]
    text1 = render(notes, NOW, repeat_interval_minutes=240)[0]
    text2 = render(notes, NOW, repeat_interval_minutes=240)[0]
    assert text1 == text2


def test_empty_notifications_renders_no_blocks():
    assert render([], NOW, repeat_interval_minutes=240) == [""]


def test_repeat_interval_under_an_hour_shown_in_minutes():
    notes = [Notification("firing", alert_row())]
    text = render(notes, NOW, repeat_interval_minutes=1)[0]
    assert "Nhắc lại sau 1 phút" in text
    assert "0.0166667h" not in text  # regression: raw hours produced ugly float


def test_repeat_interval_hours_still_shown_cleanly():
    notes = [Notification("firing", alert_row())]
    text = render(notes, NOW, repeat_interval_minutes=240)[0]
    assert "Nhắc lại sau 4h" in text


def test_vhost_disambiguates_same_named_queue_across_vhosts():
    notes = [
        Notification("firing", alert_row(vhost="/etc", queue="orders")),
        Notification("firing", alert_row(vhost="/billing", queue="orders")),
    ]
    text = render(notes, NOW, repeat_interval_minutes=240)[0]
    assert "/etc orders" in text
    assert "/billing orders" in text


def test_cluster_scoped_alert_has_no_stray_vhost_prefix():
    notes = [Notification("firing", alert_row(
        rule="monitor_scrape_failed", vhost="cluster", queue="cluster",
        annotations={"consecutive": 3, "last_error": "timeout"},
    ))]
    text = render(notes, NOW, repeat_interval_minutes=240)[0]
    assert "• RabbitMQ — 3 lần lỗi liên tiếp: timeout" in text

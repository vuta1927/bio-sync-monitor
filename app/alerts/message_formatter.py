"""Batch of Notifications -> Telegram-ready text.

Grouped by kind (firing/repeat together, resolved separate) then by rule,
HTML-escaped, split at Telegram's 4096-char limit. Wording matches the
Telegram preview panel on the approved dashboard mockup's Alerts screen.
"""

import html
from collections import defaultdict
from datetime import datetime
from zoneinfo import ZoneInfo

from app.alerts.notification import Notification
from app.db.repositories.alert_repo import AlertRow

TELEGRAM_MAX_CHARS = 4096

_RULE_LABELS = {
    "no_consumer_backlog": "Không có consumer",
    "high_backlog": "Backlog lớn",
    "dlq_growth": "DLQ nhận message mới",
    "monitor_scrape_failed": "Poll RabbitMQ thất bại",
}


def render(
    notifications: list[Notification],
    now: datetime,
    repeat_interval_minutes: int,
    display_timezone: str = "Asia/Ho_Chi_Minh",
) -> list[str]:
    """One or more text blocks (already split at 4096 chars), ready to send as-is."""
    local_now = now.astimezone(ZoneInfo(display_timezone))
    header_time = local_now.strftime("%H:%M %d/%m")

    firing_like = [n for n in notifications if n.kind in ("firing", "repeat")]
    resolved = [n for n in notifications if n.kind == "resolved"]

    blocks = []
    if firing_like:
        blocks.append(_render_group(
            "🚨", "cảnh báo", firing_like, header_time, repeat_interval_minutes
        ))
    if resolved:
        blocks.append(_render_group("✅", "đã xử lý", resolved, header_time, None))

    return _split("\n\n".join(blocks))


def _render_group(
    emoji: str, label: str, items: list[Notification],
    header_time: str, repeat_interval_minutes: int | None,
) -> str:
    header = f"{emoji} [bio-queue-monitor] {len(items)} {label} — {header_time}"

    by_rule: dict[str, list[Notification]] = defaultdict(list)
    for notification in items:
        by_rule[notification.alert.rule].append(notification)

    sections = []
    for rule, group in by_rule.items():
        rule_label = _RULE_LABELS.get(rule, rule)
        lines = "\n".join(_line_for(n.alert, n.kind == "repeat") for n in group)
        sections.append(f"[{rule_label}] ({len(group)})\n{lines}")
    body = "\n\n".join(sections)

    footer = ""
    if repeat_interval_minutes:
        footer = f"\n\nNhắc lại sau {_format_duration(repeat_interval_minutes)} nếu chưa xử lý."
    return f"{header}\n\n{body}{footer}"


def _format_duration(minutes: int) -> str:
    if minutes < 60:
        return f"{minutes} phút"
    return f"{minutes / 60:g}h"


def _line_for(alert: AlertRow, is_repeat: bool) -> str:
    queue = html.escape(alert.queue or "", quote=False)
    # vhost prefix disambiguates same-named queues across vhosts (e.g. /etc,
    # /billing, /ops all monitored in the target deployment)
    vhost = html.escape(alert.vhost or "", quote=False)
    label = f"{vhost} {queue}" if vhost and vhost != "cluster" else queue
    annotations = alert.annotations or {}

    if alert.rule in ("no_consumer_backlog", "high_backlog"):
        ready = annotations.get("messages_ready", "?")
        consumers = annotations.get("consumers", 0)
        started = alert.started_at or alert.first_seen
        minutes = max(0, int((_now_or(alert) - started).total_seconds() // 60))
        line = f"• {label} — {ready} msg chờ, {consumers} consumer, {minutes} phút"
    elif alert.rule == "dlq_growth":
        total = annotations.get("total_messages", "?")
        line = f"• {label} — +{alert.event_total} msg (tổng {total})"
    elif alert.rule == "monitor_scrape_failed":
        consecutive = annotations.get("consecutive", "?")
        last_error = html.escape(str(annotations.get("last_error", "")), quote=False)[:120]
        line = f"• RabbitMQ — {consecutive} lần lỗi liên tiếp: {last_error}"
    else:
        line = f"• {label}"

    return f"{line} (nhắc lại)" if is_repeat else line


def _now_or(alert: AlertRow) -> datetime:
    # duration display uses last_seen as "now" — the freshest timestamp the
    # alert row carries, avoiding a hidden datetime.now() call in a formatter
    return alert.last_seen


def _split(text: str) -> list[str]:
    if len(text) <= TELEGRAM_MAX_CHARS:
        return [text]
    chunks: list[str] = []
    current: list[str] = []
    current_len = 0
    for line in text.split("\n"):
        add_len = len(line) + 1
        if current and current_len + add_len > TELEGRAM_MAX_CHARS:
            chunks.append("\n".join(current))
            current, current_len = [], 0
        current.append(line)
        current_len += add_len
    if current:
        chunks.append("\n".join(current))
    return chunks

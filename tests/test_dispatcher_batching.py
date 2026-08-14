"""NotificationDispatcher: batching, retry/failure persistence, overflow,
live config re-read (batch window, telegram_enabled, alert_send_resolved)."""

from datetime import UTC, datetime

from app.alerts.channels.base import ChannelSendError
from app.alerts.dispatcher import MAX_QUEUE_SIZE, NotificationDispatcher
from app.alerts.notification import Notification
from app.config.runtime_model import EffectiveConfig, RuntimeConfig
from app.db.repositories.alert_repo import AlertRow
from tests.conftest import make_settings
from tests.factories import FakeAlertRepo, condition


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self) -> float:
        return self.now


class NoSleep:
    async def __call__(self, seconds: float) -> None:
        return None


class FakeConfigService:
    def __init__(self, runtime: RuntimeConfig):
        self._cfg = EffectiveConfig(runtime, version=1, source="db")

    def get(self) -> EffectiveConfig:
        return self._cfg

    def set_runtime(self, runtime: RuntimeConfig) -> None:
        self._cfg = EffectiveConfig(runtime, version=self._cfg.version + 1, source="db")


class FakeChannel:
    name = "telegram"

    def __init__(self, fail_times: int = 0):
        self.fail_times = fail_times
        self.sent_texts: list[str] = []
        self.targets: list[str | None] = []

    async def send(self, text: str, target_override: str | None = None) -> None:
        self.targets.append(target_override)
        if self.fail_times > 0:
            self.fail_times -= 1
            raise ChannelSendError(500, "transient")
        self.sent_texts.append(text)


class FakeNotificationRepo:
    def __init__(self):
        self.rows: list[dict] = []

    async def insert(self, **kwargs) -> None:
        self.rows.append(kwargs)


def make_alert_row(alert_id: int, rule: str = "no_consumer_backlog") -> Notification:
    cond = condition(rule=rule, queue=f"q{alert_id}")
    row = AlertRow(
        id=alert_id, dedup_key=cond.dedup_key, rule=rule, vhost="/", queue=f"q{alert_id}",
        state="firing", severity="warning", first_seen=datetime.now(UTC),
        started_at=datetime.now(UTC), last_seen=datetime.now(UTC), resolved_at=None,
        last_notified_at=None, notify_count=0, event_total=0, labels={}, annotations={},
    )
    return Notification("firing", row)


def build(runtime: RuntimeConfig | None = None, fail_times: int = 0):
    clock = FakeClock()
    settings = make_settings()
    default_runtime = RuntimeConfig(telegram_enabled=True, telegram_chat_id="c1")
    config_service = FakeConfigService(runtime or default_runtime)
    alert_repo = FakeAlertRepo()
    notification_repo = FakeNotificationRepo()
    channel = FakeChannel(fail_times=fail_times)
    dispatcher = NotificationDispatcher(
        config_service=config_service, settings=settings, alert_repo=alert_repo,
        notification_repo=notification_repo, channels={"telegram": channel},
        rate_limiters={}, clock=clock, sleep=NoSleep(),
    )
    return dispatcher, clock, config_service, alert_repo, notification_repo, channel


async def test_five_notifications_inside_window_produce_one_send():
    dispatcher, clock, _, alert_repo, _, channel = build(
        RuntimeConfig(telegram_enabled=True, telegram_chat_id="c1", alert_batch_window_seconds=60)
    )
    notes = [make_alert_row(i) for i in range(1, 6)]
    for n in notes:
        alert_repo.rows[n.alert.id] = n.alert
    await dispatcher.enqueue(notes)

    clock.now = 10  # well within the 60s window, but count(5) < 20 too ⇒ not due yet
    await dispatcher._maybe_flush()
    assert channel.sent_texts == []

    clock.now = 61  # window elapsed
    await dispatcher._maybe_flush()
    assert len(channel.sent_texts) == 1  # one message for all 5


async def test_send_failure_leaves_last_notified_at_unchanged():
    dispatcher, clock, _, alert_repo, notification_repo, channel = build(fail_times=99)
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 100
    await dispatcher._maybe_flush(force=True)

    assert notification_repo.rows[-1]["status"] == "failed"
    assert alert_repo.rows[1].last_notified_at is None
    assert alert_repo.rows[1].notify_count == 0


async def test_transient_failure_recovers_within_retries():
    dispatcher, clock, _, alert_repo, notification_repo, channel = build(fail_times=2)
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 100
    await dispatcher._maybe_flush(force=True)

    assert len(channel.sent_texts) == 1
    assert notification_repo.rows[-1]["status"] == "sent"
    assert alert_repo.rows[1].last_notified_at is not None


async def test_overflow_drops_oldest_with_counter():
    dispatcher, *_ = build()
    notes = [make_alert_row(i) for i in range(1, MAX_QUEUE_SIZE + 5)]
    await dispatcher.enqueue(notes)
    assert len(dispatcher._buffer) == MAX_QUEUE_SIZE
    assert dispatcher.dropped_count == 4
    # the oldest were dropped, most recent kept
    assert dispatcher._buffer[-1][1].alert.id == notes[-1].alert.id


async def test_batch_window_shortened_mid_buffer_flushes_sooner():
    dispatcher, clock, config_service, alert_repo, _, channel = build(
        RuntimeConfig(telegram_enabled=True, telegram_chat_id="c1", alert_batch_window_seconds=300)
    )
    clock.now = 10  # enqueued_at = 10
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 12
    await dispatcher._maybe_flush()
    assert channel.sent_texts == []  # age=2s, still well under the 300s window

    # operator shortens the window via the Config screen
    config_service.set_runtime(
        RuntimeConfig(telegram_enabled=True, telegram_chat_id="c1", alert_batch_window_seconds=5)
    )
    clock.now = 13  # age=3s, still under the NEW 5s window ⇒ not yet due
    await dispatcher._maybe_flush()
    assert channel.sent_texts == []

    clock.now = 16  # age=6s, now past the shortened window
    await dispatcher._maybe_flush()
    assert len(channel.sent_texts) == 1


async def test_telegram_disabled_skips_send_without_crashing():
    dispatcher, clock, _, alert_repo, notification_repo, channel = build(
        RuntimeConfig(telegram_enabled=False, telegram_chat_id="c1")
    )
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 1000
    await dispatcher._maybe_flush(force=True)

    assert channel.sent_texts == []
    assert notification_repo.rows == []
    assert alert_repo.rows[1].last_notified_at is None


async def test_send_resolved_false_drops_resolved_notifications():
    dispatcher, clock, _, alert_repo, notification_repo, channel = build(
        RuntimeConfig(telegram_enabled=True, telegram_chat_id="c1", alert_send_resolved=False)
    )
    resolved_note = make_alert_row(1)
    resolved_note = Notification("resolved", resolved_note.alert)
    alert_repo.rows[1] = resolved_note.alert
    await dispatcher.enqueue([resolved_note])

    clock.now = 1000
    await dispatcher._maybe_flush(force=True)

    assert channel.sent_texts == []
    assert notification_repo.rows == []


async def test_live_chat_id_used_not_stale_construction_value():
    dispatcher, clock, config_service, alert_repo, _, channel = build(
        RuntimeConfig(telegram_enabled=True, telegram_chat_id="old-chat")
    )
    config_service.set_runtime(RuntimeConfig(telegram_enabled=True, telegram_chat_id="new-chat"))
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 1000
    await dispatcher._maybe_flush(force=True)

    assert channel.targets[-1] == "new-chat"


def build_multi_channel(
    runtime: RuntimeConfig, telegram_fail_times: int = 0, smtp_fail_times: int = 0
):
    """Two channels wired at once — telegram + smtp — to exercise the
    per-channel concurrent-send/touch_notified path (dispatcher.py's
    asyncio.gather across channels), which every other test in this file
    only exercises with a single channel."""
    clock = FakeClock()
    settings = make_settings()
    config_service = FakeConfigService(runtime)
    alert_repo = FakeAlertRepo()
    notification_repo = FakeNotificationRepo()
    telegram = FakeChannel(fail_times=telegram_fail_times)
    telegram.name = "telegram"
    smtp = FakeChannel(fail_times=smtp_fail_times)
    smtp.name = "smtp"
    dispatcher = NotificationDispatcher(
        config_service=config_service, settings=settings, alert_repo=alert_repo,
        notification_repo=notification_repo, channels={"telegram": telegram, "smtp": smtp},
        rate_limiters={}, clock=clock, sleep=NoSleep(),
    )
    return dispatcher, clock, alert_repo, notification_repo, telegram, smtp


async def test_one_channel_failing_does_not_block_the_other_delivering():
    dispatcher, clock, alert_repo, notification_repo, telegram, smtp = build_multi_channel(
        RuntimeConfig(
            telegram_enabled=True, telegram_chat_id="c1",
            smtp_enabled=True, smtp_recipients=["ops@example.com"],
        ),
        smtp_fail_times=99,  # smtp always fails, telegram always succeeds
    )
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 1000
    await dispatcher._maybe_flush(force=True)

    assert len(telegram.sent_texts) == 1
    assert smtp.sent_texts == []
    # one alert_notifications row per channel, differing status
    statuses = {row["channel"]: row["status"] for row in notification_repo.rows}
    assert statuses == {"telegram": "sent", "smtp": "failed"}
    # >=1 channel succeeded ⇒ touch_notified still fires (does not starve telegram)
    assert alert_repo.rows[1].last_notified_at is not None


async def test_both_channels_failing_leaves_last_notified_at_unchanged():
    dispatcher, clock, alert_repo, notification_repo, telegram, smtp = build_multi_channel(
        RuntimeConfig(
            telegram_enabled=True, telegram_chat_id="c1",
            smtp_enabled=True, smtp_recipients=["ops@example.com"],
        ),
        telegram_fail_times=99, smtp_fail_times=99,
    )
    note = make_alert_row(1)
    alert_repo.rows[1] = note.alert
    await dispatcher.enqueue([note])

    clock.now = 1000
    await dispatcher._maybe_flush(force=True)

    statuses = {row["channel"]: row["status"] for row in notification_repo.rows}
    assert statuses == {"telegram": "failed", "smtp": "failed"}
    assert alert_repo.rows[1].last_notified_at is None

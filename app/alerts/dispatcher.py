"""Bounded notification buffer + batch-window flusher + per-channel send/retry/persist.

Anti-spam knobs (batch window, repeat interval, send-resolved, chat id) are
read from ConfigService.get() on every flush — never captured once at
construction — so a Config-screen save applies without restart.

A plain guarded list (not asyncio.Queue) backs the buffer: flushing needs to
atomically snapshot-and-clear the whole buffer under one lock, which a Queue
doesn't do cleanly, and a list is simpler to drive from tests.
"""

import asyncio
import logging
import time
from collections.abc import Awaitable, Callable
from contextlib import suppress
from datetime import UTC, datetime

from app.alerts import message_formatter
from app.alerts.channels.base import AlertChannel, ChannelSendError
from app.alerts.notification import Notification
from app.alerts.rate_limiter import RateLimiter
from app.config.config_service import ConfigService
from app.config.settings import Settings
from app.db.repositories.alert_repo import AlertRepo
from app.db.repositories.notification_repo import NotificationRepo

logger = logging.getLogger("app.alerts.dispatcher")

MAX_QUEUE_SIZE = 500
FLUSH_TICK_SECONDS = 1.0
COUNT_FLUSH_THRESHOLD = 20
RETRY_BACKOFFS = (1, 3, 9, None)  # None = final attempt, no further sleep


def _target_for(channel_name: str, cfg) -> str | None:
    if channel_name == "telegram":
        return cfg.telegram_chat_id or None
    if channel_name == "smtp":
        return ", ".join(cfg.smtp_recipients) or None
    return None


def _channel_enabled(channel_name: str, cfg) -> bool:
    if channel_name == "telegram":
        return cfg.telegram_enabled
    if channel_name == "smtp":
        return cfg.smtp_enabled
    return True


class NotificationDispatcher:
    def __init__(
        self,
        config_service: ConfigService,
        settings: Settings,
        alert_repo: AlertRepo,
        notification_repo: NotificationRepo,
        channels: dict[str, AlertChannel],
        rate_limiters: dict[str, RateLimiter],
        clock: Callable[[], float] = time.monotonic,
        sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
    ):
        self._config_service = config_service
        self._settings = settings
        self._alert_repo = alert_repo
        self._notification_repo = notification_repo
        self._channels = channels
        self._rate_limiters = rate_limiters
        self._clock = clock
        self._sleep = sleep
        self._buffer: list[tuple[float, Notification]] = []  # (enqueued_at, notification)
        self._lock = asyncio.Lock()
        self._stop = asyncio.Event()
        self.dropped_count = 0

    def stop(self) -> None:
        self._stop.set()

    async def enqueue(self, notifications: list[Notification]) -> None:
        if not notifications:
            return
        async with self._lock:
            now = self._clock()
            for notification in notifications:
                if len(self._buffer) >= MAX_QUEUE_SIZE:
                    self._buffer.pop(0)
                    self.dropped_count += 1
                    logger.warning(
                        "notification buffer overflow, dropped oldest (total dropped=%s)",
                        self.dropped_count,
                    )
                self._buffer.append((now, notification))

    async def run_forever(self) -> None:
        while not self._stop.is_set():
            await self._maybe_flush()
            with suppress(TimeoutError):
                await asyncio.wait_for(self._stop.wait(), timeout=FLUSH_TICK_SECONDS)
        await self._maybe_flush(force=True)  # drain on shutdown

    async def _maybe_flush(self, force: bool = False) -> None:
        cfg = self._config_service.get().runtime
        async with self._lock:
            if not self._buffer:
                return
            oldest_age = self._clock() - self._buffer[0][0]
            due = force or oldest_age >= cfg.alert_batch_window_seconds
            due = due or len(self._buffer) >= COUNT_FLUSH_THRESHOLD
            if not due:
                return
            batch = [item[1] for item in self._buffer]
            self._buffer.clear()
        await self._flush_batch(batch, cfg)

    async def _flush_batch(self, batch: list[Notification], cfg) -> None:
        # applied live: a UI toggle flipped mid-buffer takes effect on this flush
        filtered = [n for n in batch if n.kind != "resolved" or cfg.alert_send_resolved]
        if not filtered:
            return
        now = datetime.now(UTC)
        texts = message_formatter.render(
            filtered, now, cfg.alert_repeat_interval_minutes, self._settings.display_timezone
        )
        alert_ids = [n.alert.id for n in filtered]

        enabled = [
            (name, channel) for name, channel in self._channels.items()
            if _channel_enabled(name, cfg)
        ]
        if not enabled:
            return

        # Concurrent across channels so a slow/failing channel (e.g. an SMTP
        # relay timing out) never delays or blocks another channel's delivery.
        # touch_notified fires once >=1 channel succeeds, per-channel success/
        # failure is still recorded individually via _notification_repo.insert
        # inside _send_one (one alert_notifications row per channel).
        results = await asyncio.gather(
            *(
                self._send_all_texts(name, channel, texts, alert_ids, _target_for(name, cfg))
                for name, channel in enabled
            ),
            return_exceptions=True,
        )
        any_success = False
        for (name, _channel), result in zip(enabled, results, strict=True):
            if isinstance(result, BaseException):
                logger.error("channel %s raised unexpectedly during flush: %r", name, result)
                continue
            if result:
                any_success = True

        if any_success:
            await self._alert_repo.touch_notified(alert_ids, now)

    async def _send_all_texts(
        self, channel_name: str, channel: AlertChannel, texts: list[str],
        alert_ids: list[int], target: str | None,
    ) -> bool:
        channel_ok = True
        for text in texts:
            ok = await self._send_one(channel_name, channel, text, alert_ids, target)
            channel_ok = channel_ok and ok
        return channel_ok

    async def _send_one(
        self, channel_name: str, channel: AlertChannel, text: str,
        alert_ids: list[int], target: str | None,
    ) -> bool:
        limiter = self._rate_limiters.get(channel_name)
        last_error: Exception | None = None
        for attempt, backoff in enumerate(RETRY_BACKOFFS):
            if limiter:
                await limiter.acquire()
            try:
                await channel.send(text, target_override=target)
                await self._notification_repo.insert(
                    ts=datetime.now(UTC), channel=channel_name, kind="batch",
                    alert_ids=alert_ids, status="sent", error=None, preview=text[:500],
                )
                return True
            except ChannelSendError as exc:
                last_error = exc
                logger.warning("%s send attempt %s failed: %s", channel_name, attempt + 1, exc)
                if backoff is not None:
                    await self._sleep(backoff)

        await self._notification_repo.insert(
            ts=datetime.now(UTC), channel=channel_name, kind="batch",
            alert_ids=alert_ids, status="failed", error=str(last_error)[:500], preview=text[:500],
        )
        return False

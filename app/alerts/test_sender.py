"""send_test(): immediate delivery, bypasses batching, per-channel cooldown.

Used by the Config screen's "gửi tin thử" button — must accept an UNSAVED
target (chat id typed but not yet saved) so operators validate before saving.
"""

import time
from collections.abc import Callable
from dataclasses import dataclass
from datetime import UTC, datetime

from app.alerts.channels.base import AlertChannel, ChannelSendError
from app.alerts.rate_limiter import RateLimiter
from app.db.repositories.notification_repo import NotificationRepo

COOLDOWN_SECONDS = 30
TEST_MESSAGE = "🧪 [bio-queue-monitor] Tin nhắn thử — cấu hình đang hoạt động đúng."


class TestSendCooldown(Exception):
    """Raised when a test send is attempted before the per-channel cooldown elapses."""

    __test__ = False  # not a pytest test case despite the name


@dataclass(frozen=True)
class TestSendResult:
    ok: bool
    latency_ms: int
    error: str | None


class TestSender:
    __test__ = False  # not a pytest test case despite the name

    def __init__(
        self, notification_repo: NotificationRepo, clock: Callable[[], float] = time.monotonic
    ):
        self._notification_repo = notification_repo
        self._clock = clock
        self._last_attempt: dict[str, float] = {}

    async def send_test(
        self,
        channel_name: str,
        channel: AlertChannel,
        target_override: str | None,
        rate_limiter: RateLimiter | None,
        actor: str,
    ) -> TestSendResult:
        now_mono = self._clock()
        last = self._last_attempt.get(channel_name)
        if last is not None and (now_mono - last) < COOLDOWN_SECONDS:
            raise TestSendCooldown(f"{channel_name}: đang trong thời gian chờ, thử lại sau")
        self._last_attempt[channel_name] = now_mono

        if not target_override:
            result = TestSendResult(ok=False, latency_ms=0, error="target chưa được cấu hình")
            await self._record(channel_name, result, actor)
            return result

        if rate_limiter:
            await rate_limiter.acquire()
        start = self._clock()
        try:
            await channel.send(TEST_MESSAGE, target_override=target_override)
            result = TestSendResult(
                ok=True, latency_ms=int((self._clock() - start) * 1000), error=None
            )
        except ChannelSendError as exc:
            result = TestSendResult(
                ok=False, latency_ms=int((self._clock() - start) * 1000), error=str(exc)[:500]
            )
        await self._record(channel_name, result, actor)
        return result

    async def _record(self, channel_name: str, result: TestSendResult, actor: str) -> None:
        await self._notification_repo.insert(
            ts=datetime.now(UTC), channel=channel_name, kind="test", alert_ids=[],
            status="sent" if result.ok else "failed", error=result.error,
            preview=f"test send by {actor}"[:500],
        )

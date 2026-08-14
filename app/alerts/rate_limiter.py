"""Async token bucket for outbound channel sends (Telegram: ~20/min to a group).

clock/sleep are injectable so tests can advance time deterministically without
real wall-clock waits.
"""

import asyncio
import time
from collections.abc import Awaitable, Callable


class RateLimiter:
    def __init__(
        self,
        max_per_min: int,
        min_spacing_seconds: float = 3.0,
        clock: Callable[[], float] = time.monotonic,
        sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
    ):
        self._capacity = max_per_min
        self._refill_rate = max_per_min / 60.0  # tokens per second
        self._min_spacing = min_spacing_seconds
        self._clock = clock
        self._sleep = sleep
        self._tokens = float(max_per_min)
        self._last_refill = clock()
        self._last_acquire: float | None = None
        self._lock = asyncio.Lock()

    async def acquire(self) -> None:
        async with self._lock:
            while True:
                now = self._clock()
                self._tokens = min(
                    self._capacity, self._tokens + (now - self._last_refill) * self._refill_rate
                )
                self._last_refill = now

                spacing_remaining = 0.0
                if self._last_acquire is not None:
                    spacing_remaining = self._min_spacing - (now - self._last_acquire)

                if self._tokens >= 1 and spacing_remaining <= 0:
                    self._tokens -= 1
                    self._last_acquire = now
                    return

                token_wait = (1 - self._tokens) / self._refill_rate if self._tokens < 1 else 0.0
                await self._sleep(max(spacing_remaining, token_wait, 0.05))

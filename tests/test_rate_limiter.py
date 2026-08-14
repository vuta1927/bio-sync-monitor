"""RateLimiter: token bucket + min spacing, deterministic via fake clock/sleep."""

from app.alerts.rate_limiter import RateLimiter


class FakeClock:
    """Fake clock/sleep pair: sleep() advances the same clock it reports, so no
    real wall-clock time passes while still exercising the real wait logic."""

    def __init__(self):
        self.now = 0.0
        self.total_slept = 0.0

    def clock(self) -> float:
        return self.now

    async def sleep(self, seconds: float) -> None:
        self.now += seconds
        self.total_slept += seconds


async def test_acquire_within_capacity_does_not_wait():
    fake = FakeClock()
    limiter = RateLimiter(max_per_min=20, min_spacing_seconds=0, clock=fake.clock, sleep=fake.sleep)
    await limiter.acquire()
    assert fake.total_slept == 0.0


async def test_min_spacing_enforced_between_acquires():
    fake = FakeClock()
    limiter = RateLimiter(
        max_per_min=1000, min_spacing_seconds=3.0, clock=fake.clock, sleep=fake.sleep
    )
    await limiter.acquire()
    await limiter.acquire()
    assert fake.total_slept >= 3.0


async def test_25_sends_in_a_minute_delays_at_least_one():
    fake = FakeClock()
    limiter = RateLimiter(max_per_min=20, min_spacing_seconds=0, clock=fake.clock, sleep=fake.sleep)
    for _ in range(25):
        await limiter.acquire()
    # 25 sends against a 20/min bucket must have required at least some waiting
    assert fake.total_slept > 0.0


async def test_tokens_refill_over_time():
    fake = FakeClock()
    limiter = RateLimiter(max_per_min=60, min_spacing_seconds=0, clock=fake.clock, sleep=fake.sleep)
    for _ in range(60):
        await limiter.acquire()  # drain the initial full bucket
    slept_after_drain = fake.total_slept
    fake.now += 60  # simulate a minute passing without going through sleep()
    await limiter.acquire()  # should proceed immediately, bucket refilled
    assert fake.total_slept == slept_after_drain

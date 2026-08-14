"""FakeClock for injectable monotonic time control in tests.
Allows advancing time without sleeping, essential for testing time-dependent
rules like 'for_minutes' elapsed checks and batch-window thresholds."""


class FakeClock:
    """Monotonic time mock that can be stepped forward for testing."""

    def __init__(self, start_time: float = 0.0):
        self.now = start_time

    def __call__(self) -> float:
        """Return current time. Can be stepped via .now = value."""
        return self.now

    def advance(self, seconds: float) -> None:
        """Move time forward by N seconds."""
        self.now += seconds

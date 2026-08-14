"""FakeChannel implementing AlertChannel protocol for integration/e2e testing.
Allows injection into the app without making real Telegram/SMTP calls."""

from app.alerts.channels.base import AlertChannel, ChannelSendError


class FakeChannel(AlertChannel):
    """In-memory alert channel for testing. Can be configured to fail N times
    before succeeding, and tracks all sent messages for assertions."""

    def __init__(self, name: str = "fake", fail_times: int = 0):
        self.name = name
        self.fail_times = fail_times
        self.sent_texts: list[str] = []
        self.targets: list[str | None] = []

    async def send(self, text: str, target_override: str | None = None) -> None:
        """Send a message. Fails the first `fail_times` attempts, then succeeds.

        Args:
            text: Message text to send
            target_override: Optional recipient override (e.g. specific email)

        Raises:
            ChannelSendError: On first `fail_times` calls
        """
        self.targets.append(target_override)
        if self.fail_times > 0:
            self.fail_times -= 1
            raise ChannelSendError(500, "transient")
        self.sent_texts.append(text)

    async def aclose(self) -> None:
        """Cleanup (no-op for fake)."""
        pass

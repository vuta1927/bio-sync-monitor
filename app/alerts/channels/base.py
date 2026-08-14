"""AlertChannel protocol: every channel (Telegram now, SMTP in phase 06) implements send()."""

from typing import Protocol


class ChannelSendError(Exception):
    def __init__(self, status: int | None, description: str):
        super().__init__(f"channel send failed (status={status}): {description}")
        self.status = status
        self.description = description


class AlertChannel(Protocol):
    name: str

    async def send(self, text: str, target_override: str | None = None) -> None:
        """Raise ChannelSendError on failure. target_override lets a test-send use
        an unsaved chat id / recipient without touching stored config."""
        ...

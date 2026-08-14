"""One alert transition awaiting delivery to a channel."""

from dataclasses import dataclass

from app.db.repositories.alert_repo import AlertRow


@dataclass(frozen=True)
class Notification:
    kind: str  # "firing" | "repeat" | "resolved"
    alert: AlertRow

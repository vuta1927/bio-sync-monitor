"""Config API request/response models.

SECURITY: responses carry `RuntimeConfig` (structurally secret-free) plus a
`secrets_status` block of {configured, hint} only — never a value. A masked
value the UI could round-trip back would itself be a hazard.
"""

from datetime import datetime

from pydantic import BaseModel

from app.config.runtime_model import RuntimeConfig
from app.config.settings import Settings


class SecretStatus(BaseModel):
    configured: bool
    hint: str  # e.g. "7912••••" or "" when not configured


class ConfigResponse(BaseModel):
    data: RuntimeConfig
    version: int
    updated_by: str
    updated_at: datetime | None
    secrets_status: dict[str, SecretStatus]


class ConfigUpdateRequest(BaseModel):
    data: dict  # merge-patch onto current config; validated as RuntimeConfig server-side
    version: int


class PreviewMatchesRequest(BaseModel):
    vhosts: list[str] = []
    auto_discover: bool = True
    include_patterns: list[str] = ["*"]
    exclude_patterns: list[str] = []
    dlq_patterns: list[str] = []


class TestMessageRequest(BaseModel):
    channel: str = "telegram"
    target_override: str | None = None  # unsaved chat id, validated before saving


class OverrideRequest(BaseModel):
    vhost: str | None = None
    queue_pattern: str
    rule: str | None = None
    alerts_enabled: bool = True
    params: dict = {}
    note: str | None = None


def _hint(value: str) -> str:
    if not value:
        return ""
    return f"{value[:4]}{'•' * 8}" if len(value) > 4 else "•" * len(value)


def build_secrets_status(settings: Settings) -> dict[str, SecretStatus]:
    # dashboard_password is deliberately excluded: it's the operator's OWN
    # login credential, not a channel/connection secret the Config screen's
    # cards need to display status for (not part of the mockup's 4 sections),
    # and even a partial hint would leak 4 chars of it to any logged-in user.
    fields = {
        "rabbitmq_password": settings.rabbitmq_password.get_secret_value(),
        "telegram_bot_token": settings.telegram_bot_token.get_secret_value(),
        "smtp_password": settings.smtp_password.get_secret_value(),
    }
    return {
        name: SecretStatus(configured=bool(value), hint=_hint(value))
        for name, value in fields.items()
    }

"""Runtime (DB-editable) config model.

SECURITY INVARIANT: RuntimeConfig has NO secret fields (passwords, tokens).
model_validate() therefore silently drops any secret a client posts — the
two-tier config boundary is structural, not a review convention.
"""

from dataclasses import dataclass
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, field_validator

from app.config.settings import Settings


class RuntimeConfig(BaseModel):
    model_config = ConfigDict(extra="ignore")  # unknown/secret keys are dropped, not stored

    # --- polling scope ---
    vhosts: list[str] = []  # empty = all vhosts
    poll_interval_seconds: int = Field(30, ge=10)
    auto_discover: bool = True  # False = include_patterns are EXACT names, no globbing
    include_patterns: list[str] = ["*"]
    exclude_patterns: list[str] = ["amq.*"]
    dlq_patterns: list[str] = ["*.dlq", "*-dlq", "*.dead-letter"]

    # --- rules ---
    rule_no_consumer_enabled: bool = True
    rule_no_consumer_min_ready: int = Field(1, ge=1)
    rule_no_consumer_for_minutes: int = Field(10, ge=1)
    rule_dlq_enabled: bool = True
    rule_dlq_min_delta: int = Field(1, ge=1)
    rule_scrape_fail_enabled: bool = True
    rule_scrape_fail_after: int = Field(3, ge=1)
    rule_high_backlog_enabled: bool = False  # optional rule from mockup, default OFF
    rule_high_backlog_threshold: int = Field(5000, ge=1)
    rule_high_backlog_for_minutes: int = Field(10, ge=1)

    # --- alert dispatch / anti-spam ---
    alert_batch_window_seconds: int = Field(60, ge=1)
    alert_repeat_interval_minutes: int = Field(240, ge=1)
    alert_resolve_grace_cycles: int = Field(1, ge=0)
    alert_send_resolved: bool = True
    dlq_resolve_after_minutes: int = Field(60, ge=1)

    # --- channels (non-secret parts only; tokens/passwords stay in env Settings) ---
    telegram_enabled: bool = False
    telegram_chat_id: str = ""
    smtp_enabled: bool = False
    smtp_host: str = ""
    smtp_port: int = 587
    smtp_from: str = ""
    smtp_recipients: list[str] = []

    @field_validator("include_patterns")
    @classmethod
    def _at_least_one_include(cls, value: list[str]) -> list[str]:
        if not value:
            raise ValueError("include_patterns must contain at least one pattern")
        return value

    @classmethod
    def from_settings(cls, settings: Settings) -> "RuntimeConfig":
        """Env values act as seed defaults for the DB overlay (first boot / fallback)."""
        return cls(
            vhosts=settings.vhost_list,
            poll_interval_seconds=settings.poll_interval_seconds,
            include_patterns=settings.include_globs,
            exclude_patterns=settings.exclude_globs,
            dlq_patterns=settings.dlq_globs,
            rule_no_consumer_enabled=settings.rule_no_consumer_enabled,
            rule_no_consumer_min_ready=settings.rule_no_consumer_min_ready,
            rule_no_consumer_for_minutes=settings.rule_no_consumer_for_minutes,
            rule_dlq_enabled=settings.rule_dlq_enabled,
            rule_scrape_fail_after=settings.scrape_fail_alert_after,
            alert_batch_window_seconds=settings.alert_batch_window_seconds,
            alert_repeat_interval_minutes=settings.alert_repeat_interval_minutes,
            alert_resolve_grace_cycles=settings.alert_resolve_grace_cycles,
            alert_send_resolved=settings.alert_send_resolved,
            telegram_enabled=settings.telegram_enabled,
            telegram_chat_id=settings.telegram_chat_id,
            smtp_enabled=settings.smtp_enabled,
            smtp_host=settings.smtp_host,
            smtp_port=settings.smtp_port,
            smtp_from=settings.smtp_from,
            smtp_recipients=settings.smtp_recipients,
        )


@dataclass(frozen=True)
class EffectiveConfig:
    """One frozen config snapshot per poll cycle — poller/rules/alerting all read
    the same instance so components never disagree mid-cycle."""

    runtime: RuntimeConfig
    version: int  # app_config.version; 0 = env-fallback (no DB row)
    source: str  # "db" | "env-fallback"

    def __getattr__(self, name: str) -> Any:  # delegate reads to runtime fields
        return getattr(self.runtime, name)

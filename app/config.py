"""Typed application settings loaded from env vars / .env.

Single source of configuration for every module. Secrets (passwords, tokens)
live ONLY here as env vars — never stored in DB, always masked in logs/UI.
"""

from functools import lru_cache

from pydantic import field_validator, model_validator
from pydantic_settings import BaseSettings, SettingsConfigDict


def _csv(value: str) -> list[str]:
    return [item.strip() for item in value.split(",") if item.strip()]


class Settings(BaseSettings):
    model_config = SettingsConfigDict(env_file=".env", env_file_encoding="utf-8", extra="ignore")

    # --- app ---
    app_env: str = "dev"
    log_level: str = "INFO"
    http_port: int = 8080
    display_timezone: str = "Asia/Ho_Chi_Minh"

    # --- database ---
    database_url: str  # required, e.g. postgresql://user:pass@localhost:5432/bioqueue

    # --- rabbitmq management api ---
    rabbitmq_mgmt_url: str  # required, e.g. http://localhost:15672
    rabbitmq_user: str = "guest"
    rabbitmq_password: str  # required
    rabbitmq_vhosts: str = ""  # csv; empty means all vhosts
    rabbitmq_verify_tls: bool = True
    poll_interval_seconds: int = 30
    poll_timeout_seconds: int = 10

    # --- queue filters (glob patterns, csv) ---
    queue_include_patterns: str = "*"
    queue_exclude_patterns: str = "amq.*"
    dlq_patterns: str = "*.dlq,*-dlq,*.dead-letter"

    # --- alert rules ---
    rule_no_consumer_enabled: bool = True
    rule_no_consumer_for_minutes: int = 10
    rule_no_consumer_min_ready: int = 1
    rule_dlq_enabled: bool = True
    scrape_fail_alert_after: int = 3  # consecutive poll failures before alerting

    # --- alert dispatch / anti-spam ---
    alert_batch_window_seconds: int = 60
    alert_repeat_interval_minutes: int = 240
    alert_resolve_grace_cycles: int = 1
    alert_send_resolved: bool = True

    # --- telegram channel ---
    telegram_enabled: bool = False
    telegram_bot_token: str = ""
    telegram_chat_id: str = ""
    telegram_max_msg_per_min: int = 18  # keep under Telegram's ~20/min group limit

    # --- smtp channel (later phase) ---
    smtp_enabled: bool = False
    smtp_host: str = ""
    smtp_port: int = 587
    smtp_user: str = ""
    smtp_password: str = ""
    smtp_from: str = ""
    smtp_to: str = ""  # csv recipients
    smtp_starttls: bool = True

    # --- dashboard ---
    dashboard_auth_enabled: bool = True
    dashboard_user: str = "admin"
    dashboard_password: str = ""

    # --- retention ---
    snapshot_retention_days: int = 30
    event_retention_days: int = 180

    # --- csv/glob helpers ---
    @property
    def vhost_list(self) -> list[str]:
        return _csv(self.rabbitmq_vhosts)

    @property
    def include_globs(self) -> list[str]:
        return _csv(self.queue_include_patterns)

    @property
    def exclude_globs(self) -> list[str]:
        return _csv(self.queue_exclude_patterns)

    @property
    def dlq_globs(self) -> list[str]:
        return _csv(self.dlq_patterns)

    @property
    def smtp_recipients(self) -> list[str]:
        return _csv(self.smtp_to)

    # --- validators ---
    @field_validator("poll_interval_seconds")
    @classmethod
    def _poll_interval_floor(cls, value: int) -> int:
        if value < 10:
            raise ValueError("poll_interval_seconds must be >= 10")
        return value

    @field_validator("rabbitmq_mgmt_url")
    @classmethod
    def _mgmt_url_shape(cls, value: str) -> str:
        value = value.rstrip("/")
        if not value.startswith(("http://", "https://")):
            raise ValueError("rabbitmq_mgmt_url must start with http:// or https://")
        return value

    @model_validator(mode="after")
    def _cross_field_rules(self) -> "Settings":
        if self.telegram_enabled and not (self.telegram_bot_token and self.telegram_chat_id):
            raise ValueError("telegram_enabled requires telegram_bot_token and telegram_chat_id")
        if self.smtp_enabled and not (self.smtp_host and self.smtp_from and self.smtp_to):
            raise ValueError("smtp_enabled requires smtp_host, smtp_from and smtp_to")
        if self.dashboard_auth_enabled and not self.dashboard_password:
            raise ValueError("dashboard_auth_enabled requires dashboard_password to be set")
        return self


@lru_cache
def get_settings() -> Settings:
    return Settings()

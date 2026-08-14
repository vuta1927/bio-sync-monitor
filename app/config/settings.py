"""Typed application settings loaded from env vars / .env.

Single source of configuration for every module. Secrets use SecretStr so they
never appear in repr/model_dump logs — access real values via get_secret_value().
"""

from functools import lru_cache

from pydantic import Field, SecretStr, ValidationError, field_validator, model_validator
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
    # SecretStr: DSN embeds the password, must never reach logs/repr
    database_url: SecretStr  # required, e.g. postgresql://user:pass@localhost:5432/bioqueue

    # --- rabbitmq management api ---
    rabbitmq_mgmt_url: str  # required, e.g. http://localhost:15672
    rabbitmq_user: str = "guest"
    rabbitmq_password: SecretStr  # required
    rabbitmq_vhosts: str = ""  # csv; empty means all vhosts
    rabbitmq_verify_tls: bool = True
    poll_interval_seconds: int = Field(30, ge=10)
    poll_timeout_seconds: int = Field(10, ge=1)

    # --- queue filters (glob patterns, csv) ---
    queue_include_patterns: str = "*"
    queue_exclude_patterns: str = "amq.*"
    dlq_patterns: str = "*.dlq,*-dlq,*.dead-letter"

    # --- alert rules ---
    rule_no_consumer_enabled: bool = True
    rule_no_consumer_for_minutes: int = Field(10, ge=1)
    rule_no_consumer_min_ready: int = Field(1, ge=1)
    rule_dlq_enabled: bool = True
    scrape_fail_alert_after: int = Field(3, ge=1)  # consecutive poll failures before alerting

    # --- alert dispatch / anti-spam ---
    alert_batch_window_seconds: int = Field(60, ge=1)
    alert_repeat_interval_minutes: int = Field(240, ge=1)
    alert_resolve_grace_cycles: int = Field(1, ge=0)
    alert_send_resolved: bool = True

    # --- telegram channel ---
    telegram_enabled: bool = False
    telegram_bot_token: SecretStr = SecretStr("")
    telegram_chat_id: str = ""
    telegram_max_msg_per_min: int = Field(18, ge=1)  # stay under Telegram's ~20/min group limit

    # --- smtp channel (later phase) ---
    smtp_enabled: bool = False
    smtp_host: str = ""
    smtp_port: int = 587
    smtp_user: str = ""
    smtp_password: SecretStr = SecretStr("")
    smtp_from: str = ""
    smtp_to: str = ""  # csv recipients
    smtp_starttls: bool = True

    # --- dashboard ---
    dashboard_auth_enabled: bool = True
    dashboard_user: str = "admin"
    dashboard_password: SecretStr = SecretStr("")

    # --- retention ---
    snapshot_retention_days: int = Field(30, ge=1)
    event_retention_days: int = Field(180, ge=1)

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
    @field_validator("rabbitmq_mgmt_url")
    @classmethod
    def _mgmt_url_shape(cls, value: str) -> str:
        value = value.rstrip("/")
        if not value.startswith(("http://", "https://")):
            raise ValueError("rabbitmq_mgmt_url must start with http:// or https://")
        return value

    @model_validator(mode="after")
    def _cross_field_rules(self) -> "Settings":
        if self.poll_timeout_seconds >= self.poll_interval_seconds:
            raise ValueError(
                "poll_timeout_seconds must be smaller than poll_interval_seconds "
                "(overlapping polls otherwise)"
            )
        if self.telegram_enabled and not (
            self.telegram_bot_token.get_secret_value() and self.telegram_chat_id
        ):
            raise ValueError("telegram_enabled requires telegram_bot_token and telegram_chat_id")
        if self.smtp_enabled and not (self.smtp_host and self.smtp_from and self.smtp_to):
            raise ValueError("smtp_enabled requires smtp_host, smtp_from and smtp_to")
        if self.dashboard_auth_enabled and not self.dashboard_password.get_secret_value():
            raise ValueError("dashboard_auth_enabled requires dashboard_password to be set")
        return self


@lru_cache
def get_settings() -> Settings:
    """Load settings; on invalid config raise a sanitized error WITHOUT secret values.

    Raw pydantic ValidationError embeds input values (secrets included) in its
    message/traceback — never let it escape to console at startup.
    """
    try:
        return Settings()
    except ValidationError as exc:
        details = "; ".join(
            f"{'.'.join(str(part) for part in err['loc']) or 'settings'}: {err['msg']}"
            for err in exc.errors(include_input=False, include_url=False)
        )
        raise RuntimeError(f"invalid configuration: {details}") from None

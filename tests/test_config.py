"""Settings: defaults, csv parsing, validators, fail-fast on missing required."""

import pytest
from pydantic import ValidationError

from app.config import Settings

# minimal valid config; _env_file=None isolates tests from a local .env
BASE = {
    "_env_file": None,
    "database_url": "postgresql://u:p@localhost:5432/bioqueue",
    "rabbitmq_mgmt_url": "http://localhost:15672",
    "rabbitmq_password": "s3cret",
    "dashboard_password": "dash-pass",
}


def make_settings(**overrides) -> Settings:
    return Settings(**{**BASE, **overrides})


def test_defaults():
    s = make_settings()
    assert s.poll_interval_seconds == 30
    assert s.rule_no_consumer_for_minutes == 10
    assert s.alert_batch_window_seconds == 60
    assert s.telegram_enabled is False
    assert s.include_globs == ["*"]
    assert s.exclude_globs == ["amq.*"]


def test_csv_parsing():
    s = make_settings(
        rabbitmq_vhosts=" /etc, /billing ",
        dlq_patterns="*.dlq, dlx.*",
        smtp_to="a@x.vn,b@x.vn",
    )
    assert s.vhost_list == ["/etc", "/billing"]
    assert s.dlq_globs == ["*.dlq", "dlx.*"]
    assert s.smtp_recipients == ["a@x.vn", "b@x.vn"]


def test_empty_vhosts_means_all():
    assert make_settings(rabbitmq_vhosts="").vhost_list == []


def test_mgmt_url_trailing_slash_stripped():
    s = make_settings(rabbitmq_mgmt_url="https://mq.example.vn:15672/")
    assert s.rabbitmq_mgmt_url == "https://mq.example.vn:15672"


def test_mgmt_url_must_be_http():
    with pytest.raises(ValidationError, match="http"):
        make_settings(rabbitmq_mgmt_url="amqp://localhost:5672")


def test_poll_interval_floor():
    with pytest.raises(ValidationError, match="poll_interval_seconds"):
        make_settings(poll_interval_seconds=5)


def test_missing_required_fails_fast(monkeypatch):
    for var in ("DATABASE_URL", "RABBITMQ_MGMT_URL", "RABBITMQ_PASSWORD"):
        monkeypatch.delenv(var, raising=False)
    with pytest.raises(ValidationError, match="database_url"):
        Settings(_env_file=None)


def test_telegram_enabled_requires_token_and_chat():
    with pytest.raises(ValidationError, match="telegram"):
        make_settings(telegram_enabled=True, telegram_bot_token="", telegram_chat_id="")
    s = make_settings(telegram_enabled=True, telegram_bot_token="t", telegram_chat_id="c")
    assert s.telegram_enabled is True


def test_smtp_enabled_requires_host_from_to():
    with pytest.raises(ValidationError, match="smtp"):
        make_settings(smtp_enabled=True)


def test_dashboard_auth_requires_password():
    with pytest.raises(ValidationError, match="dashboard_password"):
        make_settings(dashboard_password="")
    # disabling auth lifts the requirement
    s = make_settings(dashboard_password="", dashboard_auth_enabled=False)
    assert s.dashboard_auth_enabled is False

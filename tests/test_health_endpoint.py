"""Health endpoint (no-lifespan mode) + startup config-dump redaction."""

from fastapi.testclient import TestClient
from pydantic import SecretStr

from app import __version__
from app.config import get_settings
from app.logging_setup import redact
from app.main import create_app

# distinctive values so leak assertions cannot pass by accident
REQUIRED_ENV = {
    "DATABASE_URL": "postgresql://u:db-secret-in-dsn@localhost:5432/bioqueue",
    "RABBITMQ_MGMT_URL": "http://localhost:15672",
    "RABBITMQ_PASSWORD": "super-secret-value",
    "DASHBOARD_PASSWORD": "dash-secret-value",
}


def test_healthz_ok_without_lifespan():
    # lifespan (DB, poller) not started: healthz must still answer, not 500
    client = TestClient(create_app())
    response = client.get("/healthz")
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "ok"
    assert body["version"] == __version__
    assert body["uptime_s"] >= 0
    assert "db_ok" not in body  # infra fields appear only once lifespan wired them


def test_startup_config_dump_masks_all_secrets(monkeypatch):
    """Guards the exact expression lifespan logs: redact(settings.model_dump()).
    Catches anyone adding a new plain-str secret field to Settings later."""
    for key, value in REQUIRED_ENV.items():
        monkeypatch.setenv(key, value)
    get_settings.cache_clear()
    dumped = str(redact(get_settings().model_dump()))
    get_settings.cache_clear()
    for secret in ("super-secret-value", "db-secret-in-dsn", "dash-secret-value"):
        assert secret not in dumped
    assert "***" in dumped


def test_redact_masks_secret_keys_and_secretstr():
    out = redact(
        {
            "rabbitmq_password": SecretStr("x"),
            "telegram_bot_token": "y",
            "http_port": 8080,
        }
    )
    assert out["rabbitmq_password"] == "***"
    assert out["telegram_bot_token"] == "***"
    assert out["http_port"] == 8080


def test_redact_scrubs_url_userinfo_regardless_of_key():
    # key name doesn't match secret regex — password must still be scrubbed from the DSN
    out = redact({"some_url": "postgresql://user:hidden-pw@host:5432/db"})
    assert "hidden-pw" not in out["some_url"]
    assert out["some_url"] == "postgresql://user:***@host:5432/db"


def test_redact_keeps_empty_secrets_visible_as_empty():
    assert redact({"smtp_password": ""})["smtp_password"] == ""
    assert redact({"smtp_password": SecretStr("")})["smtp_password"] == ""

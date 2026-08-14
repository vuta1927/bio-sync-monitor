"""Health endpoint + startup logging redaction."""


from fastapi.testclient import TestClient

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


def _client(monkeypatch) -> TestClient:
    for key, value in REQUIRED_ENV.items():
        monkeypatch.setenv(key, value)
    get_settings.cache_clear()
    return TestClient(create_app())


def test_healthz_ok(monkeypatch):
    with _client(monkeypatch) as client:
        response = client.get("/healthz")
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "ok"
    assert body["version"] == __version__
    assert body["uptime_s"] >= 0


# capsys (not caplog): configure_logging() replaces root handlers, which detaches
# caplog's capture handler — the real stdout stream is what we assert on anyway.
def test_startup_log_masks_secrets(monkeypatch, capsys):
    for key, value in REQUIRED_ENV.items():
        monkeypatch.setenv(key, value)
    get_settings.cache_clear()
    with TestClient(create_app()) as client:
        client.get("/healthz")
    out = capsys.readouterr().out
    for secret in ("super-secret-value", "db-secret-in-dsn", "dash-secret-value"):
        assert secret not in out
    assert "***" in out


def test_redact_masks_secret_keys_and_secretstr():
    from pydantic import SecretStr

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
    from pydantic import SecretStr

    assert redact({"smtp_password": ""})["smtp_password"] == ""
    assert redact({"smtp_password": SecretStr("")})["smtp_password"] == ""

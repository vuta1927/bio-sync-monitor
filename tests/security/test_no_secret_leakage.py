"""Security tests: verify secrets (SMTP password, etc.) never appear in config responses,
pages, or logs. Supplement existing test_config_secret_leak.py with SMTP-specific cases."""

import pytest

from tests.conftest import make_settings
from tests.web_helpers import basic_auth, build_test_app

SECRET_MARKERS = [
    "super-secret-smtp-pw",
    "super-secret-rmq-pw",
    "super-secret-bot-token",
    "super-secret-dash-pw",
]


def auth_client(app):
    from fastapi.testclient import TestClient
    client = TestClient(app)
    client.headers.update(basic_auth("admin", "secret"))
    return client


def build_app_with_distinctive_secrets(monkeypatch):
    app = build_test_app(monkeypatch)
    # Note: SMTP validation requires all of host, from, and recipients when enabled
    # Use smtp_to (comma-separated) for recipients list
    app.state.settings = make_settings(
        smtp_password="super-secret-smtp-pw",
        smtp_enabled=True,
        smtp_host="mail.example.com",
        smtp_port=587,
        smtp_from="alerts@example.com",
        smtp_to="ops@example.com",  # recipients as comma-separated string
        rabbitmq_password="super-secret-rmq-pw",
        telegram_bot_token="super-secret-bot-token",
        telegram_enabled=True,
        telegram_chat_id="c1",
        dashboard_password="super-secret-dash-pw",
    )
    return app


@pytest.mark.security
def test_smtp_password_never_in_config_response(monkeypatch):
    """SMTP password should never appear in /api/config response."""
    app = build_app_with_distinctive_secrets(monkeypatch)
    response = auth_client(app).get("/api/config")
    for marker in SECRET_MARKERS:
        assert marker not in response.text, f"Secret {marker} leaked in config response"


@pytest.mark.security
def test_smtp_password_never_in_config_page_html(monkeypatch):
    """SMTP password should never appear in /config page HTML."""
    app = build_app_with_distinctive_secrets(monkeypatch)
    response = auth_client(app).get("/config")
    for marker in SECRET_MARKERS:
        assert marker not in response.text, f"Secret {marker} leaked in config page"


@pytest.mark.security
def test_smtp_password_hint_shown_not_value(monkeypatch):
    """SMTP password should show a hint (configured: true) but not the value."""
    app = build_app_with_distinctive_secrets(monkeypatch)
    body = auth_client(app).get("/api/config").json()
    assert "secrets_status" in body
    assert "smtp_password" in body["secrets_status"]
    status = body["secrets_status"]["smtp_password"]
    assert status["configured"] is True
    assert "super-secret-smtp-pw" not in status.get("hint", "")


@pytest.mark.security
def test_posting_smtp_password_is_silently_dropped(monkeypatch):
    """Attempting to POST an smtp_password should be silently ignored."""
    app = build_app_with_distinctive_secrets(monkeypatch)
    response = auth_client(app).put("/api/config", json={
        "data": {"smtp_password": "LEAKED-VALUE", "poll_interval_seconds": 50},
        "version": 1,
    })
    assert response.status_code == 200
    body = response.json()
    assert "smtp_password" not in body["data"]
    assert "LEAKED-VALUE" not in response.text
    assert body["data"]["poll_interval_seconds"] == 50


@pytest.mark.security
def test_env_smtp_password_still_applies_after_drop(monkeypatch):
    """After silently dropping a POST'd smtp_password, env value should still be used."""
    app = build_app_with_distinctive_secrets(monkeypatch)
    auth_client(app).put("/api/config", json={
        "data": {"smtp_password": "LEAKED-VALUE"},
        "version": 1,
    })
    # Env-sourced password is untouched
    assert app.state.settings.smtp_password.get_secret_value() == "super-secret-smtp-pw"


@pytest.mark.security
def test_unauthenticated_config_write_rejected(monkeypatch):
    """Config write endpoints should reject unauthenticated requests."""
    app = build_test_app(monkeypatch, auth_enabled=True)
    from fastapi.testclient import TestClient
    client = TestClient(app)

    # No auth header
    response = client.put("/api/config", json={
        "data": {"poll_interval_seconds": 50},
        "version": 1,
    })
    assert response.status_code in (401, 403), f"Expected 401/403, got {response.status_code}"


@pytest.mark.security
def test_unauthenticated_test_message_rejected(monkeypatch):
    """Test message endpoints should reject unauthenticated requests."""
    app = build_test_app(monkeypatch, auth_enabled=True)
    from fastapi.testclient import TestClient
    client = TestClient(app)

    payload = {"channel": "telegram", "target": "test"}
    response = client.post("/api/config/test-message", json=payload)
    assert response.status_code in (401, 403), (
        f"Expected 401/403, got {response.status_code}"
    )

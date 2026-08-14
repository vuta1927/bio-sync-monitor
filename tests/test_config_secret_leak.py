"""No secret value may appear anywhere in a config response body or the
rendered /config page — only {configured, hint}. Posting a secret-named key
is silently dropped and the env value still applies."""

from tests.conftest import make_settings
from tests.web_helpers import basic_auth, build_test_app

SECRET_MARKERS = ["super-secret-rmq-pw", "super-secret-bot-token", "super-secret-dash-pw"]


def auth_client(app):
    from fastapi.testclient import TestClient
    client = TestClient(app)
    client.headers.update(basic_auth("admin", "secret"))
    return client


def build_app_with_distinctive_secrets(monkeypatch):
    app = build_test_app(monkeypatch)
    # distinctive values so a leak assertion can't pass by accident; auth
    # still uses "secret" (matches build_test_app's env, not this object)
    app.state.settings = make_settings(
        rabbitmq_password="super-secret-rmq-pw",
        telegram_bot_token="super-secret-bot-token",
        telegram_enabled=True, telegram_chat_id="c1",
        dashboard_password="super-secret-dash-pw",
    )
    return app


def test_get_config_response_never_contains_secret_values(monkeypatch):
    app = build_app_with_distinctive_secrets(monkeypatch)
    response = auth_client(app).get("/api/config")
    for marker in SECRET_MARKERS:
        assert marker not in response.text


def test_config_page_html_never_contains_secret_values(monkeypatch):
    app = build_app_with_distinctive_secrets(monkeypatch)
    response = auth_client(app).get("/config")
    for marker in SECRET_MARKERS:
        assert marker not in response.text


def test_secrets_status_carries_only_booleans_and_hints(monkeypatch):
    app = build_app_with_distinctive_secrets(monkeypatch)
    body = auth_client(app).get("/api/config").json()
    status = body["secrets_status"]["telegram_bot_token"]
    assert status["configured"] is True
    assert "super-secret-bot-token" not in status["hint"]
    assert status["hint"] != ""  # a hint IS shown, just not the raw value


def test_posting_secret_named_key_is_silently_dropped(monkeypatch):
    app = build_app_with_distinctive_secrets(monkeypatch)
    response = auth_client(app).put("/api/config", json={
        "data": {"telegram_bot_token": "LEAKED-VALUE", "poll_interval_seconds": 45},
        "version": 1,
    })
    assert response.status_code == 200
    body = response.json()
    assert "telegram_bot_token" not in body["data"]
    assert "LEAKED-VALUE" not in response.text
    assert body["data"]["poll_interval_seconds"] == 45  # the real field still saved


def test_env_secret_still_applies_after_drop(monkeypatch):
    app = build_app_with_distinctive_secrets(monkeypatch)
    auth_client(app).put("/api/config", json={
        "data": {"telegram_bot_token": "LEAKED-VALUE"}, "version": 1,
    })
    # the env-sourced secret is untouched — settings object never received the write
    assert app.state.settings.telegram_bot_token.get_secret_value() == "super-secret-bot-token"


def test_unconfigured_secret_shows_empty_hint(monkeypatch):
    app = build_test_app(monkeypatch)  # smtp_password left at default (empty)
    body = auth_client(app).get("/api/config").json()
    status = body["secrets_status"]["smtp_password"]
    assert status["configured"] is False
    assert status["hint"] == ""


def test_dashboard_password_never_appears_in_secrets_status(monkeypatch):
    """dashboard_password is the operator's OWN login credential, not a
    channel secret the Config screen displays — even a hint would leak
    part of it to any already-authenticated user."""
    app = build_app_with_distinctive_secrets(monkeypatch)
    body = auth_client(app).get("/api/config").json()
    assert "dashboard_password" not in body["secrets_status"]

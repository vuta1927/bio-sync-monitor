"""Router-level Basic auth: 401 without header, 200 with correct creds,
disabled-mode bypass, wrong password 401, generic message (no user-not-found leak)."""

import base64

from fastapi.testclient import TestClient

from tests.web_helpers import build_test_app


def basic_header(user: str, password: str) -> dict:
    token = base64.b64encode(f"{user}:{password}".encode()).decode()
    return {"Authorization": f"Basic {token}"}


def test_no_credentials_returns_401(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    response = client.get("/")
    assert response.status_code == 401
    assert "WWW-Authenticate" in response.headers


def test_correct_credentials_returns_200(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    response = client.get("/", headers=basic_header("admin", "secret"))
    assert response.status_code == 200


def test_wrong_password_returns_401_generic(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    response = client.get("/", headers=basic_header("admin", "wrong"))
    assert response.status_code == 401
    assert "user" not in response.text.lower()  # no "user not found" style leak


def test_wrong_username_returns_401(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    response = client.get("/", headers=basic_header("nobody", "secret"))
    assert response.status_code == 401


def test_auth_disabled_bypasses_check(monkeypatch):
    app = build_test_app(monkeypatch, auth_enabled=False)
    client = TestClient(app)
    response = client.get("/")
    assert response.status_code == 200


def test_healthz_never_requires_auth(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    response = client.get("/healthz")
    assert response.status_code == 200


def test_config_page_also_requires_auth(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    assert client.get("/config").status_code == 401
    assert client.get("/config", headers=basic_header("admin", "secret")).status_code == 200


def test_api_endpoints_require_auth(monkeypatch):
    app = build_test_app(monkeypatch)
    client = TestClient(app)
    assert client.get("/api/queues").status_code == 401
    assert client.get("/api/config").status_code == 401

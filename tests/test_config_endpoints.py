"""Config API: GET shape, PUT happy path bumps version, stale version 409,
invalid value 422 (unchanged), preview parity with queue_filter.select(),
test-connection, test-message cooldown, override CRUD + bad param rejection."""

from app.config.runtime_model import RuntimeConfig
from app.rabbitmq import queue_filter
from tests.web_helpers import basic_auth, build_test_app, queue_row


def auth_client(app):
    from fastapi.testclient import TestClient
    client = TestClient(app)
    client.headers.update(basic_auth("admin", "secret"))
    return client


def test_get_config_shape(monkeypatch):
    app = build_test_app(monkeypatch, runtime=RuntimeConfig(poll_interval_seconds=45))
    body = auth_client(app).get("/api/config").json()
    assert body["data"]["poll_interval_seconds"] == 45
    assert body["version"] == 1
    assert "secrets_status" in body


def test_put_config_bumps_version_and_sets_updated_by(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).put(
        "/api/config", json={"data": {"poll_interval_seconds": 45}, "version": 1}
    )
    assert response.status_code == 200
    body = response.json()
    assert body["version"] == 2
    assert body["data"]["poll_interval_seconds"] == 45
    assert body["updated_by"] == "admin"


def test_put_config_stale_version_returns_409(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).put(
        "/api/config", json={"data": {"poll_interval_seconds": 45}, "version": 99}
    )
    assert response.status_code == 409
    assert app.state.config_service.get().version == 1  # unchanged


def test_put_config_invalid_value_returns_422_with_field_errors(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).put(
        "/api/config", json={"data": {"poll_interval_seconds": 1}, "version": 1}
    )
    assert response.status_code == 422
    detail = response.json()["detail"]
    assert any("poll_interval_seconds" in str(e.get("field", "")) for e in detail)
    assert app.state.config_service.get().version == 1  # DB unchanged


def test_preview_matches_agrees_with_shared_queue_filter(monkeypatch):
    rows = [
        queue_row(queue="etc.orders", vhost="/etc"),
        queue_row(queue="amq.gen-abc", vhost="/etc"),
        queue_row(queue="etc.orders.dlq", vhost="/etc", is_dlq=True),
    ]
    app = build_test_app(monkeypatch, queues=rows)
    body = {
        "vhosts": ["/etc"], "auto_discover": True,
        "include_patterns": ["etc.*"], "exclude_patterns": ["amq.*"],
        "dlq_patterns": ["*.dlq"],
    }
    response = auth_client(app).post("/api/config/preview-matches", json=body)
    result = response.json()

    # cross-check against the SAME function the poller uses
    from app.rabbitmq.queue_sample import QueueSample
    samples = [
        QueueSample(vhost=r.vhost, name=r.queue, messages=0, messages_ready=0,
                   messages_unacked=0, consumers=0, publish_rate=0, deliver_rate=0,
                   ack_rate=0, publish_total=None)
        for r in rows
    ]
    cfg = RuntimeConfig(vhosts=["/etc"], include_patterns=["etc.*"],
                        exclude_patterns=["amq.*"], dlq_patterns=["*.dlq"])
    expected = queue_filter.select(samples, cfg)
    assert result["matched"] == len(expected.selected)
    assert result["excluded"] == expected.excluded_count


def test_test_connection_ok(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).post("/api/config/test-connection")
    body = response.json()
    assert body["ok"] is True
    assert body["rabbitmq_version"] == "3.13.7"


def test_test_connection_failure_readable_not_stack_trace(monkeypatch):
    app = build_test_app(monkeypatch, mgmt_fail=True)
    body = auth_client(app).post("/api/config/test-connection").json()
    assert body["ok"] is False
    assert "Traceback" not in body["error"]


def test_test_connection_cooldown_429(monkeypatch):
    app = build_test_app(monkeypatch)
    client = auth_client(app)
    assert client.post("/api/config/test-connection").status_code == 200
    assert client.post("/api/config/test-connection").status_code == 429


def test_override_crud_round_trip(monkeypatch):
    app = build_test_app(monkeypatch)
    client = auth_client(app)
    created = client.post("/api/config/overrides", json={
        "queue_pattern": "etc.transaction.sync", "rule": "no_consumer_backlog",
        "alerts_enabled": True, "params": {"for_minutes": 2}, "note": "critical queue",
    }).json()
    override_id = created["id"]

    listed = client.get("/api/config/overrides").json()["overrides"]
    assert any(o["id"] == override_id for o in listed)

    deleted = client.delete(f"/api/config/overrides/{override_id}")
    assert deleted.status_code == 200
    listed_after = client.get("/api/config/overrides").json()["overrides"]
    assert not any(o["id"] == override_id for o in listed_after)


def test_override_empty_pattern_rejected(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).post(
        "/api/config/overrides", json={"queue_pattern": "  ", "params": {}}
    )
    assert response.status_code == 422


def test_override_unknown_param_key_rejected(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).post("/api/config/overrides", json={
        "queue_pattern": "orders", "params": {"totally_unknown_key": 1},
    })
    assert response.status_code == 422


def test_override_delete_missing_returns_404(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).delete("/api/config/overrides/9999")
    assert response.status_code == 404


def test_test_message_delivers_using_unsaved_target(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).post(
        "/api/config/test-message",
        json={"channel": "telegram", "target_override": "unsaved-chat-id"},
    )
    assert response.status_code == 200
    body = response.json()
    assert body["ok"] is True
    channel = app.state.channels["telegram"]
    assert channel.sent[0][1] == "unsaved-chat-id"  # unsaved id used, not stored config


def test_test_message_second_call_within_cooldown_returns_429(monkeypatch):
    app = build_test_app(monkeypatch)
    client = auth_client(app)
    body = {"channel": "telegram", "target_override": "chat-1"}
    assert client.post("/api/config/test-message", json=body).status_code == 200
    assert client.post("/api/config/test-message", json=body).status_code == 429


def test_test_message_unknown_channel_404(monkeypatch):
    app = build_test_app(monkeypatch)
    response = auth_client(app).post(
        "/api/config/test-message", json={"channel": "carrier-pigeon"}
    )
    assert response.status_code == 404


def test_test_connection_logs_actor(monkeypatch, caplog):
    import logging
    app = build_test_app(monkeypatch)
    with caplog.at_level(logging.INFO, logger="app.web.config"):
        auth_client(app).post("/api/config/test-connection")
    assert "admin" in caplog.text


def test_delete_override_logs_actor(monkeypatch, caplog):
    import logging
    app = build_test_app(monkeypatch)
    client = auth_client(app)
    override_id = client.post("/api/config/overrides", json={
        "queue_pattern": "orders", "params": {},
    }).json()["id"]
    with caplog.at_level(logging.INFO, logger="app.web.config"):
        client.delete(f"/api/config/overrides/{override_id}")
    assert "admin" in caplog.text
    assert str(override_id) in caplog.text

"""JSON API: response shapes, param clamping (limit/days never dump the table),
poll-now 409 when a poll is in flight."""

from fastapi.testclient import TestClient

from tests.web_helpers import basic_auth, build_test_app, queue_row


def auth_client(app) -> TestClient:
    client = TestClient(app)
    client.headers.update(basic_auth("admin", "secret"))
    return client


def test_queues_shape(monkeypatch):
    app = build_test_app(monkeypatch, queues=[queue_row(queue="orders", ready=5, consumers=0)])
    body = auth_client(app).get("/api/queues").json()
    assert body["queues"][0]["queue"] == "orders"
    assert body["queues"][0]["no_consumer_backlog"] is True


def test_queues_dlq_never_flagged_no_consumer_backlog(monkeypatch):
    app = build_test_app(monkeypatch, queues=[queue_row(queue="orders.dlq", is_dlq=True)])
    body = auth_client(app).get("/api/queues").json()
    assert body["queues"][0]["no_consumer_backlog"] is False


def test_dlq_events_limit_clamped_to_500(monkeypatch):
    app = build_test_app(monkeypatch)
    captured = {}

    async def list_filtered(*, queue, days, limit, offset):
        captured["limit"], captured["days"] = limit, days
        return []
    app.state.dlq_event_repo.list_filtered = list_filtered

    auth_client(app).get("/api/dlq-events?limit=99999&days=9999")
    assert captured["limit"] == 500
    assert captured["days"] == 90


def test_dlq_events_limit_floor_is_1(monkeypatch):
    app = build_test_app(monkeypatch)
    captured = {}

    async def list_filtered(*, queue, days, limit, offset):
        captured["limit"] = limit
        return []
    app.state.dlq_event_repo.list_filtered = list_filtered

    auth_client(app).get("/api/dlq-events?limit=0")
    assert captured["limit"] == 1


def test_reports_daily_weeks_days_clamped(monkeypatch):
    app = build_test_app(monkeypatch)
    captured = {}

    async def daily_summary(days, tz):
        captured["days"] = days
        return []
    app.state.report_repo.daily_summary = daily_summary

    auth_client(app).get("/api/reports/daily?days=99999")
    assert captured["days"] == 90


def test_poll_now_returns_result(monkeypatch):
    app = build_test_app(monkeypatch)

    class Result:
        ok = True
        samples = [1, 2, 3]
        error = None

    async def trigger_manual():
        return Result()
    app.state.poll_service.trigger_manual = trigger_manual

    body = auth_client(app).post("/api/poll-now").json()
    assert body == {"ok": True, "queue_count": 3, "error": None}


def test_poll_now_409_when_already_in_flight(monkeypatch):
    app = build_test_app(monkeypatch)

    async def trigger_manual():
        return None
    app.state.poll_service.trigger_manual = trigger_manual

    response = auth_client(app).post("/api/poll-now")
    assert response.status_code == 409


def test_poll_now_logs_actor(monkeypatch, caplog):
    import logging
    app = build_test_app(monkeypatch)

    class Result:
        ok = True
        samples = []
        error = None

    async def trigger_manual():
        return Result()
    app.state.poll_service.trigger_manual = trigger_manual

    with caplog.at_level(logging.INFO, logger="app.web.api"):
        auth_client(app).post("/api/poll-now")
    assert "admin" in caplog.text


def test_alerts_endpoint_filters_by_state(monkeypatch):
    app = build_test_app(monkeypatch)
    from app.db.repositories.alert_repo import AlertRow
    from tests.web_helpers import NOW
    app.state.alert_repo.rows = {
        1: AlertRow(id=1, dedup_key="a", rule="r", vhost="/", queue="q1", state="firing",
                   severity="warning", first_seen=NOW, started_at=NOW, last_seen=NOW,
                   resolved_at=None, last_notified_at=None, notify_count=0, event_total=0,
                   labels={}, annotations={}),
        2: AlertRow(id=2, dedup_key="b", rule="r", vhost="/", queue="q2", state="resolved",
                   severity="warning", first_seen=NOW, started_at=NOW, last_seen=NOW,
                   resolved_at=NOW, last_notified_at=None, notify_count=0, event_total=0,
                   labels={}, annotations={}),
    }
    body = auth_client(app).get("/api/alerts?state=firing").json()
    assert body["total"] == 1
    assert body["alerts"][0]["queue"] == "q1"

"""Fakes + app builder for web-layer tests. No live DB — routes are exercised
against app.state populated with in-memory fakes, mirroring how test_health_
endpoint.py avoids running lifespan (TestClient without `with`)."""

import base64
from datetime import UTC, datetime

from app.alerts.test_sender import TestSender
from app.config.runtime_model import EffectiveConfig, RuntimeConfig
from app.db.repositories.alert_repo import AlertRow
from app.db.repositories.queue_state_repo import CurrentQueueRow
from app.main import create_app
from app.rabbitmq.mgmt_client import MgmtApiError
from tests.conftest import make_settings
from tests.factories import FakeAlertRepo

NOW = datetime(2026, 8, 14, 3, 0, tzinfo=UTC)


def basic_auth(user: str, password: str) -> dict:
    token = base64.b64encode(f"{user}:{password}".encode()).decode()
    return {"Authorization": f"Basic {token}"}


def queue_row(vhost="/", queue="demo", ready=0, consumers=0, is_dlq=False) -> CurrentQueueRow:
    return CurrentQueueRow(
        vhost=vhost, queue=queue, last_ts=NOW, messages=ready, messages_ready=ready,
        messages_unacked=0, consumers=consumers, publish_rate=1.0, deliver_rate=1.0,
        ack_rate=1.0, is_dlq=is_dlq,
    )


def alert_row(id=1, rule="no_consumer_backlog", queue="demo", state="firing") -> AlertRow:
    return AlertRow(
        id=id, dedup_key=f"{rule}:/:{queue}", rule=rule, vhost="/", queue=queue,
        state=state, severity="warning", first_seen=NOW, started_at=NOW, last_seen=NOW,
        resolved_at=None, last_notified_at=None, notify_count=0, event_total=0,
        labels={}, annotations={},
    )


class FakeQueueStateRepo:
    def __init__(self, rows=None):
        self.rows = rows or [queue_row()]

    async def list_current(self):
        return self.rows


class FakeDlqEventRepo:
    async def list_filtered(self, *, queue, days, limit, offset):
        return []

    async def count_filtered(self, *, queue, days):
        return 0

    async def daily_counts(self, days=14):
        return []

    async def list_recent(self, limit=100):
        return []


class FakeReportRepo:
    async def daily_summary(self, days, tz):
        return []

    async def weekly_summary(self, weeks, tz):
        return []

    async def top_queues(self, days, limit=20):
        return []

    async def alert_firing_minutes(self, days):
        return []


class FakeNotificationRepo:
    def __init__(self):
        self.inserted = []

    async def list_recent(self, limit=100):
        return []

    async def insert(self, **kwargs):
        self.inserted.append(kwargs)


class FakeOverrideRepo:
    def __init__(self):
        self.rows = []
        self._next_id = 1

    async def list_all(self):
        return self.rows

    async def upsert(self, *, override_id, vhost, queue_pattern, rule,
                     alerts_enabled, params, note, updated_by):
        if override_id is None:
            override_id = self._next_id
            self._next_id += 1
        row = {"id": override_id, "vhost": vhost, "queue_pattern": queue_pattern, "rule": rule,
               "alerts_enabled": alerts_enabled, "params": params, "note": note,
               "updated_by": updated_by}
        self.rows = [r for r in self.rows if r["id"] != override_id] + [row]
        return override_id

    async def delete(self, override_id):
        before = len(self.rows)
        self.rows = [r for r in self.rows if r["id"] != override_id]
        return len(self.rows) < before


class FakeConfigRepo:
    def __init__(self):
        self.row = {"data": {}, "version": 1, "updated_at": NOW, "updated_by": "seed"}

    async def load(self):
        return self.row


class FakeConfigService:
    def __init__(self, runtime: RuntimeConfig | None = None, version: int = 1):
        self._cfg = EffectiveConfig(runtime or RuntimeConfig(), version=version, source="db")
        self.saved_with = None

    def get(self):
        return self._cfg

    async def save(self, data, updated_by, expected_version):
        if expected_version != self._cfg.version:
            from app.config.config_service import ConfigConflict
            raise ConfigConflict("stale version")
        merged = {**self._cfg.runtime.model_dump(), **data}
        runtime = RuntimeConfig.model_validate(merged)  # raises ValidationError on bad input
        self.saved_with = data
        self._cfg = EffectiveConfig(runtime, version=self._cfg.version + 1, source="db")
        return self._cfg


class FakeMgmtClient:
    def __init__(self, fail: bool = False):
        self.fail = fail

    async def overview(self):
        if self.fail:
            raise MgmtApiError(0, "connection refused")
        return {"rabbitmq_version": "3.13.7", "cluster_name": "test-cluster"}


class FakePollService:
    def __init__(self):
        self.last_result = None

    async def trigger_manual(self):
        return None


class FakeChannel:
    name = "telegram"

    def __init__(self, fail: bool = False):
        self.fail = fail
        self.sent: list[tuple[str, str | None]] = []

    async def send(self, text: str, target_override: str | None = None) -> None:
        self.sent.append((text, target_override))
        if self.fail:
            from app.alerts.channels.base import ChannelSendError
            raise ChannelSendError(400, "boom")


def build_test_app(monkeypatch, *, auth_enabled=True, queues=None, mgmt_fail=False, runtime=None):
    """monkeypatch (pytest fixture, passed through by the caller) auto-reverts
    these env vars after the test — required because auth.py's require_auth
    reads the module-level cached get_settings(), not app.state.settings."""
    settings = make_settings(
        dashboard_auth_enabled=auth_enabled, dashboard_user="admin", dashboard_password="secret",
    )
    from app.config import get_settings

    monkeypatch.setenv("DATABASE_URL", settings.database_url.get_secret_value())
    monkeypatch.setenv("RABBITMQ_MGMT_URL", settings.rabbitmq_mgmt_url)
    monkeypatch.setenv("RABBITMQ_PASSWORD", settings.rabbitmq_password.get_secret_value())
    monkeypatch.setenv("DASHBOARD_PASSWORD", settings.dashboard_password.get_secret_value())
    monkeypatch.setenv("DASHBOARD_AUTH_ENABLED", str(auth_enabled).lower())
    # cache cleared here (env now matches `settings`) and again by whichever
    # test runs next that depends on get_settings() — same pattern as the
    # rest of the suite (test_config_service.py, test_health_endpoint.py)
    get_settings.cache_clear()

    app = create_app()
    app.state.settings = settings
    app.state.config_service = FakeConfigService(runtime)
    app.state.config_repo = FakeConfigRepo()
    app.state.queue_state_repo = FakeQueueStateRepo(queues)
    app.state.dlq_event_repo = FakeDlqEventRepo()
    app.state.alert_repo = FakeAlertRepo()
    app.state.notification_repo = FakeNotificationRepo()
    app.state.override_repo = FakeOverrideRepo()
    app.state.report_repo = FakeReportRepo()
    app.state.mgmt_client = FakeMgmtClient(fail=mgmt_fail)
    app.state.poll_service = FakePollService()
    app.state.channels = {"telegram": FakeChannel()}
    app.state.rate_limiters = {}
    app.state.test_sender = TestSender(FakeNotificationRepo())
    return app

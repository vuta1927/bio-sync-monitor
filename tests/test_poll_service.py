"""Poll service: persistence on success, poll_runs + failure counting on error."""

from datetime import UTC, datetime

from app.config.runtime_model import EffectiveConfig, RuntimeConfig
from app.db.repositories.queue_state_repo import PrevState
from app.poller.poll_service import PollService

RAW_QUEUES = [
    {"vhost": "/", "name": "etc.orders", "messages": 5, "messages_ready": 5,
     "messages_unacknowledged": 0, "consumers": 2},
    {"vhost": "/", "name": "etc.orders.dlq", "messages": 0, "messages_ready": 0,
     "messages_unacknowledged": 0, "consumers": 0},
    {"vhost": "/", "name": "amq.gen-xyz", "messages": 0, "messages_ready": 0,
     "messages_unacknowledged": 0, "consumers": 0},
]

PREV = {("/", "etc.orders"): PrevState(
    last_ts=datetime.now(UTC), messages=3, messages_ready=3, messages_unacked=0,
    consumers=2, publish_total=100, is_dlq=False)}


class FakeClient:
    def __init__(self, fail: bool = False):
        self.fail = fail

    async def list_queues(self, vhost=None):
        if self.fail:
            raise ConnectionError("rabbitmq unreachable")
        return RAW_QUEUES


class FakeSnapshotRepo:
    def __init__(self):
        self.batches = []

    async def insert_batch(self, ts, samples):
        self.batches.append(samples)


class FakeStateRepo:
    def __init__(self):
        self.upserts = []

    async def load_all(self):
        return PREV

    async def upsert_batch(self, ts, samples):
        self.upserts.append(samples)


class FakePollRunRepo:
    def __init__(self):
        self.rows = []

    async def insert(self, ts, ok, duration_ms, queue_count, error):
        self.rows.append({"ok": ok, "queue_count": queue_count, "error": error})


class FakeConfigService:
    def __init__(self, cfg):
        self._cfg = cfg

    async def reload(self):
        return self._cfg


def build(fail: bool = False):
    cfg = EffectiveConfig(RuntimeConfig(), version=1, source="db")
    snapshots, states, runs = FakeSnapshotRepo(), FakeStateRepo(), FakePollRunRepo()
    service = PollService(
        pool=None, client=FakeClient(fail), config_service=FakeConfigService(cfg),
        snapshot_repo=snapshots, state_repo=states, poll_run_repo=runs,
    )
    return service, cfg, snapshots, states, runs


async def test_poll_once_persists_filtered_samples():
    service, cfg, snapshots, states, runs = build()
    result = await service.poll_once(cfg)
    assert result.ok is True
    names = [s.name for s in result.samples]
    assert names == ["etc.orders", "etc.orders.dlq"]  # amq.* excluded by default
    assert result.excluded_count == 1
    assert [s.is_dlq for s in result.samples] == [False, True]
    assert result.previous == PREV
    assert snapshots.batches == [result.samples]
    assert states.upserts == [result.samples]
    assert runs.rows == [{"ok": True, "queue_count": 2, "error": None}]
    assert service.consecutive_failures == 0
    assert service.last_result is result


async def test_poll_failure_records_run_and_counts():
    service, cfg, snapshots, _, runs = build(fail=True)
    first = await service.poll_once(cfg)
    second = await service.poll_once(cfg)
    assert first.ok is False and second.ok is False
    assert first.consecutive_failures == 1
    assert second.consecutive_failures == 2
    assert snapshots.batches == []
    assert [row["ok"] for row in runs.rows] == [False, False]
    assert "rabbitmq unreachable" in runs.rows[0]["error"]


async def test_success_resets_failure_counter():
    service, cfg, *_ = build(fail=True)
    await service.poll_once(cfg)
    assert service.consecutive_failures == 1
    service._client.fail = False
    result = await service.poll_once(cfg)
    assert result.ok is True
    assert service.consecutive_failures == 0

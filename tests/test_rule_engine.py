"""Rule engine orchestration: freeze-on-failure, per-cycle thresholds, rule toggles."""

from datetime import UTC, datetime

from app.config.runtime_model import EffectiveConfig, RuntimeConfig
from app.poller.poll_service import PollResult
from app.rules.engine import RuleEngine
from app.rules.scrape_failure_tracker import ScrapeFailureTracker
from tests.factories import prev_state, sample

NOW = datetime.now(UTC)


class FakeDlqEventRepo:
    def __init__(self):
        self.inserted = []

    async def insert_batch(self, events):
        self.inserted.extend(events)


def make_engine():
    repo = FakeDlqEventRepo()
    return RuleEngine(repo, ScrapeFailureTracker()), repo


def cfg(**overrides) -> EffectiveConfig:
    return EffectiveConfig(RuntimeConfig(**overrides), version=1, source="db")


async def test_failed_poll_is_frozen_with_no_queue_conditions():
    engine, repo = make_engine()
    result = PollResult(ok=False, ts=NOW, cfg=cfg(), error="boom")
    evaluation = await engine.evaluate(result, overrides=[])
    assert evaluation.frozen is True
    assert evaluation.conditions == []  # below scrape_fail_after threshold
    assert repo.inserted == []


async def test_scrape_fail_condition_fires_after_threshold_consecutive_failures():
    engine, _ = make_engine()
    c = cfg(rule_scrape_fail_after=2)
    result = PollResult(ok=False, ts=NOW, cfg=c, error="down")
    await engine.evaluate(result, overrides=[])
    evaluation = await engine.evaluate(result, overrides=[])  # 2nd consecutive failure
    assert evaluation.frozen is True
    assert len(evaluation.conditions) == 1
    assert evaluation.conditions[0].rule == "monitor_scrape_failed"


async def test_globally_disabled_rule_is_skipped():
    engine, _ = make_engine()
    c = cfg(rule_no_consumer_enabled=False)
    samples = [sample(consumers=0, messages_ready=100)]
    result = PollResult(ok=True, ts=NOW, cfg=c, samples=samples, previous={})
    evaluation = await engine.evaluate(result, overrides=[])
    assert evaluation.conditions == []


async def test_no_consumer_rule_fires_when_enabled():
    engine, _ = make_engine()
    samples = [sample(consumers=0, messages_ready=5)]
    result = PollResult(ok=True, ts=NOW, cfg=cfg(), samples=samples, previous={})
    evaluation = await engine.evaluate(result, overrides=[])
    assert len(evaluation.conditions) == 1
    assert evaluation.conditions[0].rule == "no_consumer_backlog"


async def test_high_backlog_disabled_by_default():
    engine, _ = make_engine()
    samples = [sample(consumers=1, messages_ready=999999)]
    result = PollResult(ok=True, ts=NOW, cfg=cfg(), samples=samples, previous={})
    evaluation = await engine.evaluate(result, overrides=[])
    assert evaluation.conditions == []  # rule_high_backlog_enabled defaults False


async def test_threshold_change_between_cycles_takes_effect_immediately():
    engine, _ = make_engine()
    samples = [sample(consumers=0, messages_ready=5)]

    loose = cfg(rule_no_consumer_min_ready=10)
    result1 = PollResult(ok=True, ts=NOW, cfg=loose, samples=samples, previous={})
    evaluation1 = await engine.evaluate(result1, overrides=[])
    assert evaluation1.conditions == []  # 5 < 10

    strict = cfg(rule_no_consumer_min_ready=1)
    result2 = PollResult(ok=True, ts=NOW, cfg=strict, samples=samples, previous={})
    evaluation2 = await engine.evaluate(result2, overrides=[])
    assert len(evaluation2.conditions) == 1  # new threshold applied same cycle, no restart


async def test_dlq_growth_inserts_events_via_repo():
    engine, repo = make_engine()
    previous = {("/", "dlq"): prev_state(NOW, messages=0, publish_total=1)}
    samples = [sample(name="dlq", is_dlq=True, messages=2, publish_total=3)]
    result = PollResult(ok=True, ts=NOW, cfg=cfg(), samples=samples, previous=previous)
    evaluation = await engine.evaluate(result, overrides=[])
    assert len(evaluation.dlq_events) == 1
    assert len(repo.inserted) == 1
    assert repo.inserted[0].delta == 2


async def test_override_alerts_disabled_produces_zero_conditions_for_queue():
    engine, _ = make_engine()
    samples = [sample(name="ops.heartbeat", consumers=0, messages_ready=5)]
    result = PollResult(ok=True, ts=NOW, cfg=cfg(), samples=samples, previous={})
    overrides = [{"id": 1, "vhost": None, "queue_pattern": "ops.heartbeat", "rule": None,
                 "alerts_enabled": False, "params": {}}]
    evaluation = await engine.evaluate(result, overrides=overrides)
    assert evaluation.conditions == []

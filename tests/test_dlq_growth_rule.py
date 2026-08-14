"""dlq_growth: full decision table — publish counter primary, depth delta fallback,
counter reset re-baselines, first sighting never emits, min_delta suppression."""

from datetime import UTC, datetime

from app.rules.condition import RuleParams
from app.rules.dlq_growth_rule import evaluate
from tests.factories import prev_state, sample

NOW = datetime.now(UTC)


def always_params(min_delta: int = 1):
    def params_for(_sample):
        return RuleParams(enabled=True, thresholds={"min_delta": min_delta}, override_applied=False)
    return params_for


def test_first_sighting_never_emits():
    # no previous state at all ⇒ baseline only, no event, no condition
    conditions, events = evaluate(
        [sample(is_dlq=True, messages=5, publish_total=5)], {}, always_params(), NOW
    )
    assert conditions == [] and events == []


def test_publish_counter_increase_emits_event():
    previous = {("/", "dlq"): prev_state(NOW, messages=0, publish_total=10)}
    s = sample(name="dlq", is_dlq=True, messages=3, publish_total=13)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert len(events) == 1
    assert events[0].delta == 3
    assert events[0].detect_method == "publish_counter"
    assert len(conditions) == 1
    assert conditions[0].annotations["delta"] == 3


def test_publish_counter_reset_rebaselines_no_event():
    # node/queue restart: new counter < old ⇒ re-baseline, not a negative delta
    previous = {("/", "dlq"): prev_state(NOW, messages=1, publish_total=500)}
    s = sample(name="dlq", is_dlq=True, messages=1, publish_total=2)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert conditions == [] and events == []


def test_publish_counter_equal_no_event():
    previous = {("/", "dlq"): prev_state(NOW, messages=0, publish_total=10)}
    s = sample(name="dlq", is_dlq=True, messages=0, publish_total=10)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert conditions == [] and events == []


def test_missing_counter_falls_back_to_depth_delta():
    previous = {("/", "dlq"): prev_state(NOW, messages=2, publish_total=None)}
    s = sample(name="dlq", is_dlq=True, messages=5, publish_total=None)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert len(events) == 1
    assert events[0].delta == 3
    assert events[0].detect_method == "depth_delta"


def test_depth_delta_not_positive_no_event():
    previous = {("/", "dlq"): prev_state(NOW, messages=5, publish_total=None)}
    s = sample(name="dlq", is_dlq=True, messages=5, publish_total=None)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert conditions == [] and events == []


def test_min_delta_suppresses_event_entirely():
    previous = {("/", "dlq"): prev_state(NOW, messages=0, publish_total=10)}
    s = sample(name="dlq", is_dlq=True, messages=1, publish_total=11)  # delta=1
    conditions, events = evaluate([s], previous, always_params(min_delta=2), NOW)
    assert conditions == [] and events == []  # no event row AND no condition


def test_non_dlq_sample_ignored():
    previous = {("/", "orders"): prev_state(NOW, messages=0, publish_total=10, is_dlq=False)}
    s = sample(name="orders", is_dlq=False, messages=5, publish_total=15)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert conditions == [] and events == []


def test_override_disabled_suppresses():
    def disabled(_sample):
        return None
    previous = {("/", "dlq"): prev_state(NOW, messages=0, publish_total=10)}
    s = sample(name="dlq", is_dlq=True, messages=1, publish_total=11)
    conditions, events = evaluate([s], previous, disabled, NOW)
    assert conditions == [] and events == []


def test_multiple_messages_collapse_into_one_event_with_full_delta():
    previous = {("/", "dlq"): prev_state(NOW, messages=0, publish_total=100)}
    s = sample(name="dlq", is_dlq=True, messages=3, publish_total=103)
    conditions, events = evaluate([s], previous, always_params(), NOW)
    assert len(events) == 1
    assert events[0].delta == 3

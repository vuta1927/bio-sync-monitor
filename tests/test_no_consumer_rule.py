"""no_consumer_backlog: consumers==0 AND ready>=min_ready, DLQs always excluded."""

from datetime import UTC, datetime

from app.rules.condition import RuleParams
from app.rules.no_consumer_rule import RULE_NAME, evaluate
from tests.factories import sample

NOW = datetime.now(UTC)


def always_params(**thresholds):
    def params_for(_sample):
        return RuleParams(enabled=True, thresholds=thresholds, override_applied=False)
    return params_for


def test_zero_consumers_zero_ready_no_condition():
    conditions = evaluate([sample(consumers=0, messages_ready=0)], always_params(min_ready=1), NOW)
    assert conditions == []


def test_zero_consumers_with_backlog_fires():
    conditions = evaluate([sample(consumers=0, messages_ready=5)], always_params(min_ready=1), NOW)
    assert len(conditions) == 1
    assert conditions[0].rule == RULE_NAME
    assert conditions[0].annotations["messages_ready"] == 5


def test_has_consumer_never_fires_regardless_of_backlog():
    samples = [sample(consumers=1, messages_ready=999)]
    conditions = evaluate(samples, always_params(min_ready=1), NOW)
    assert conditions == []


def test_dlq_sample_never_fires():
    conditions = evaluate(
        [sample(consumers=0, messages_ready=100, is_dlq=True)], always_params(min_ready=1), NOW
    )
    assert conditions == []


def test_override_disabled_suppresses_condition():
    def disabled(_sample):
        return None
    conditions = evaluate([sample(consumers=0, messages_ready=5)], disabled, NOW)
    assert conditions == []


def test_min_ready_threshold_respected():
    params = always_params(min_ready=10)
    assert evaluate([sample(consumers=0, messages_ready=9)], params, NOW) == []
    assert len(evaluate([sample(consumers=0, messages_ready=10)], params, NOW)) == 1


def test_dedup_key_shape():
    conditions = evaluate(
        [sample(vhost="/etc", name="orders", consumers=0, messages_ready=1)],
        always_params(min_ready=1), NOW,
    )
    assert conditions[0].dedup_key == "no_consumer_backlog:/etc:orders"

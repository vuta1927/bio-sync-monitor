"""high_backlog: optional rule, ready > threshold regardless of consumer count."""

from datetime import UTC, datetime

from app.rules.condition import RuleParams
from app.rules.high_backlog_rule import RULE_NAME, evaluate
from tests.factories import sample

NOW = datetime.now(UTC)


def params(threshold: int):
    def params_for(_sample):
        return RuleParams(enabled=True, thresholds={"threshold": threshold}, override_applied=False)
    return params_for


def test_disabled_via_none_params_produces_nothing():
    def disabled(_sample):
        return None
    conditions = evaluate([sample(messages_ready=99999)], disabled, NOW)
    assert conditions == []


def test_over_threshold_fires_even_with_consumers():
    conditions = evaluate([sample(messages_ready=6000, consumers=3)], params(5000), NOW)
    assert len(conditions) == 1
    assert conditions[0].rule == RULE_NAME
    assert conditions[0].annotations["threshold"] == 5000


def test_at_or_under_threshold_no_condition():
    assert evaluate([sample(messages_ready=5000)], params(5000), NOW) == []
    assert evaluate([sample(messages_ready=4999)], params(5000), NOW) == []


def test_dlq_sample_never_fires():
    conditions = evaluate([sample(messages_ready=999999, is_dlq=True)], params(5000), NOW)
    assert conditions == []

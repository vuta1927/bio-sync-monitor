"""override_resolver: deterministic precedence, disable semantics, param merge."""

import random

from app.rules.override_resolver import Resolver


def override(id, vhost=None, queue_pattern="*", rule=None, alerts_enabled=True, params=None):
    return {"id": id, "vhost": vhost, "queue_pattern": queue_pattern, "rule": rule,
            "alerts_enabled": alerts_enabled, "params": params or {}}


def test_no_override_returns_global_thresholds():
    resolver = Resolver.build([])
    params = resolver.params_for("/", "orders", "no_consumer_backlog", {"min_ready": 1})
    assert params.thresholds == {"min_ready": 1}
    assert params.override_applied is False


def test_alerts_disabled_returns_none():
    resolver = Resolver.build([override(1, queue_pattern="ops.heartbeat", alerts_enabled=False)])
    assert resolver.params_for("/", "ops.heartbeat", "no_consumer_backlog", {}) is None


def test_params_override_merges_onto_global():
    resolver = Resolver.build([
        override(1, queue_pattern="etc.transaction.sync", rule="no_consumer_backlog",
                 params={"for_minutes": 2}),
    ])
    result = resolver.params_for(
        "/", "etc.transaction.sync", "no_consumer_backlog", {"min_ready": 1, "for_minutes": 10}
    )
    assert result.thresholds == {"min_ready": 1, "for_minutes": 2}
    assert result.override_applied is True


def test_exact_beats_glob():
    overrides = [
        override(1, queue_pattern="ops.*", alerts_enabled=True, params={"tag": "glob"}),
        override(2, queue_pattern="ops.heartbeat", alerts_enabled=False),
    ]
    resolver = Resolver.build(overrides)
    # exact-match override wins over the glob, and it's the disabled one
    assert resolver.params_for("/", "ops.heartbeat", "any_rule", {}) is None


def test_longer_glob_beats_shorter_glob():
    overrides = [
        override(1, queue_pattern="etc.*", params={"tag": "short"}),
        override(2, queue_pattern="etc.transaction.*", params={"tag": "long"}),
    ]
    resolver = Resolver.build(overrides)
    result = resolver.params_for("/", "etc.transaction.sync", "r", {})
    assert result.thresholds["tag"] == "long"


def test_rule_specific_beats_all_rules():
    overrides = [
        override(1, queue_pattern="orders", rule=None, params={"tag": "all"}),
        override(2, queue_pattern="orders", rule="no_consumer_backlog", params={"tag": "specific"}),
    ]
    resolver = Resolver.build(overrides)
    result = resolver.params_for("/", "orders", "no_consumer_backlog", {})
    assert result.thresholds["tag"] == "specific"
    # a different rule only matches the all-rules override
    other = resolver.params_for("/", "orders", "dlq_growth", {})
    assert other.thresholds["tag"] == "all"


def test_vhost_scoping():
    overrides = [override(1, vhost="/billing", queue_pattern="orders", alerts_enabled=False)]
    resolver = Resolver.build(overrides)
    assert resolver.params_for("/billing", "orders", "r", {}) is None
    assert resolver.params_for("/etc", "orders", "r", {}) is not None  # different vhost, no match


def test_overlapping_patterns_deterministic_across_shuffled_order():
    overrides = [
        override(1, queue_pattern="ops.*", params={"tag": "glob"}),
        override(2, queue_pattern="ops.heartbeat", params={"tag": "exact"}),
        override(3, queue_pattern="ops.heartbeat", rule="no_consumer_backlog",
                 params={"tag": "rule-exact"}),
    ]
    results = set()
    for _ in range(20):
        shuffled = overrides[:]
        random.shuffle(shuffled)
        resolver = Resolver.build(shuffled)
        result = resolver.params_for("/", "ops.heartbeat", "no_consumer_backlog", {})
        results.add(result.thresholds["tag"])
    assert results == {"rule-exact"}  # always the same winner regardless of input order

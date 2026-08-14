"""queue_filter truth table: globs, exclude precedence, exact mode, DLQ flagging."""

from app.config.runtime_model import RuntimeConfig
from app.rabbitmq.queue_filter import select
from app.rabbitmq.queue_sample import QueueSample


def sample(name: str, vhost: str = "/") -> QueueSample:
    return QueueSample(
        vhost=vhost, name=name, messages=0, messages_ready=0, messages_unacked=0,
        consumers=0, publish_rate=0.0, deliver_rate=0.0, ack_rate=0.0, publish_total=None,
    )


def cfg(**overrides) -> RuntimeConfig:
    return RuntimeConfig(**overrides)


def test_include_glob_and_exclude_wins():
    samples = [sample("etc.orders"), sample("amq.gen-abc"), sample("other.queue")]
    result = select(samples, cfg(include_patterns=["etc.*"], exclude_patterns=["amq.*"]))
    assert [s.name for s in result.selected] == ["etc.orders"]
    assert result.excluded_count == 2


def test_exclude_beats_include():
    samples = [sample("etc.tmp")]
    result = select(samples, cfg(include_patterns=["etc.*"], exclude_patterns=["*.tmp"]))
    assert result.selected == []
    assert result.excluded_count == 1


def test_dlq_flagging():
    samples = [sample("etc.orders"), sample("etc.orders.dlq"), sample("etc.x-dlq")]
    result = select(samples, cfg(include_patterns=["*"], exclude_patterns=[]))
    flags = {s.name: s.is_dlq for s in result.selected}
    assert flags == {"etc.orders": False, "etc.orders.dlq": True, "etc.x-dlq": True}


def test_exact_mode_no_globbing():
    samples = [sample("etc.orders"), sample("etc.orders.dlq"), sample("etc.other")]
    result = select(
        samples,
        cfg(auto_discover=False, include_patterns=["etc.orders", "etc.*"]),  # 'etc.*' is literal
    )
    assert [s.name for s in result.selected] == ["etc.orders"]
    assert result.excluded_count == 2


def test_case_sensitive_matching():
    result = select([sample("ETC.orders")], cfg(include_patterns=["etc.*"]))
    assert result.selected == []

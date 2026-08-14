"""Pure data shapes shared by rules and the engine.

Rules take RuleParams only — never raw config or the override table — so a
rule module can never accidentally read config mid-cycle out of band.
"""

from dataclasses import dataclass, field
from datetime import datetime
from typing import Any


def make_key(rule: str, vhost: str, queue: str) -> str:
    return f"{rule}:{vhost}:{queue}"


@dataclass(frozen=True)
class Condition:
    dedup_key: str
    rule: str
    severity: str  # "warning" | "critical"
    vhost: str
    queue: str
    labels: dict[str, str]
    annotations: dict[str, Any]
    observed_at: datetime


@dataclass(frozen=True)
class DlqEvent:
    ts: datetime
    vhost: str
    queue: str
    delta: int
    total_messages: int
    detect_method: str  # "publish_counter" | "depth_delta"


@dataclass(frozen=True)
class RuleParams:
    """Per-(queue, rule) resolved settings after override merge."""

    enabled: bool
    thresholds: dict[str, Any]
    override_applied: bool = False


@dataclass(frozen=True)
class EvaluationResult:
    conditions: list[Condition] = field(default_factory=list)
    dlq_events: list[DlqEvent] = field(default_factory=list)
    frozen: bool = False  # True ⇒ poll failed; phase 04 must not resolve alerts
    # dedup_keys of every (rule, queue) combo actually evaluated this cycle — lets
    # phase 04 tell "queue left scope" (key absent here) from "condition recovered"
    # (key present here but absent from `conditions`).
    in_scope_keys: frozenset[str] = field(default_factory=frozenset)

"""Per-rule alert lifecycle configuration.

Two kinds: 'state' rules need sustained duration before firing and get a
resolved notice; 'event' rules (dlq_growth) fire immediately on the cycle
they're observed and resolve silently after a quiet period — a `for` duration
would make an event rule never fire, and a resolved notice would double the
DLQ message volume for no operator benefit.

Built fresh from RuntimeConfig on every call (never cached) so a Config-screen
save applies on the next cycle without a restart.
"""

from dataclasses import dataclass

from app.config.runtime_model import RuntimeConfig


@dataclass(frozen=True)
class RuleSpec:
    kind: str  # "state" | "event"
    for_seconds: int  # state: time condition must hold before firing (global default)
    send_resolved: bool
    resolve_after_seconds: int  # event: quiet period before silent resolve
    severity: str


def specs_for(cfg: RuntimeConfig) -> dict[str, RuleSpec]:
    return {
        "no_consumer_backlog": RuleSpec(
            kind="state",
            for_seconds=cfg.rule_no_consumer_for_minutes * 60,
            send_resolved=True,
            resolve_after_seconds=0,
            severity="warning",
        ),
        "high_backlog": RuleSpec(
            kind="state",
            for_seconds=cfg.rule_high_backlog_for_minutes * 60,
            send_resolved=True,
            resolve_after_seconds=0,
            severity="warning",
        ),
        "dlq_growth": RuleSpec(
            kind="event",
            for_seconds=0,
            send_resolved=False,
            resolve_after_seconds=cfg.dlq_resolve_after_minutes * 60,
            severity="critical",
        ),
        "monitor_scrape_failed": RuleSpec(
            kind="state",
            for_seconds=0,  # the consecutive-failure threshold is already gated upstream
            send_resolved=True,
            resolve_after_seconds=0,
            severity="critical",
        ),
    }

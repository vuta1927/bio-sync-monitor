"""Rule engine: orchestrates enabled rules over one PollResult.

The only I/O in this phase is persisting dlq_events — kept here, not inside
the pure rule functions, so rules stay trivially unit-testable.
"""

import logging
from collections.abc import Callable
from typing import TYPE_CHECKING

from app.db.repositories.dlq_event_repo import DlqEventRepo
from app.rabbitmq.queue_sample import QueueSample
from app.rules import dlq_growth_rule, high_backlog_rule, no_consumer_rule
from app.rules.condition import EvaluationResult, RuleParams, make_key
from app.rules.override_resolver import Resolver
from app.rules.scrape_failure_tracker import CLUSTER_LABEL, ScrapeFailureTracker
from app.rules.scrape_failure_tracker import RULE_NAME as SCRAPE_FAIL_RULE_NAME

if TYPE_CHECKING:  # poll_service imports RuleEngine — avoid a runtime circular import
    from app.poller.poll_service import PollResult

logger = logging.getLogger("app.rules.engine")


def _params_for_rule(
    resolver: Resolver, rule: str, global_thresholds: dict
) -> Callable[[QueueSample], RuleParams | None]:
    def params_for(sample: QueueSample) -> RuleParams | None:
        return resolver.params_for(sample.vhost, sample.name, rule, global_thresholds)

    return params_for


class RuleEngine:
    def __init__(self, dlq_event_repo: DlqEventRepo, scrape_tracker: ScrapeFailureTracker):
        self._dlq_event_repo = dlq_event_repo
        self._scrape_tracker = scrape_tracker

    async def evaluate(self, poll_result: "PollResult", overrides: list[dict]) -> EvaluationResult:
        cfg = poll_result.cfg.runtime

        if not poll_result.ok:
            # FROZEN: a failed poll means samples are stale/absent. Evaluating
            # queue rules here would read conditions as "gone" and phase 04
            # would resolve real alerts based on absence of data, not recovery.
            self._scrape_tracker.record_failure()
            conditions = []
            if cfg.rule_scrape_fail_enabled:
                conditions = self._scrape_tracker.evaluate(
                    cfg.rule_scrape_fail_after, poll_result.ts, poll_result.error
                )
            logger.info(
                "eval FROZEN conditions=%s cfg_v=%s", len(conditions), poll_result.cfg.version
            )
            # in_scope_keys intentionally empty: the state machine's resolution pass
            # (the only consumer of in_scope_keys) is entirely skipped while frozen.
            return EvaluationResult(conditions=conditions, dlq_events=[], frozen=True)

        self._scrape_tracker.record_success()
        resolver = Resolver.build(overrides)
        conditions = []
        in_scope: set[str] = set()

        if cfg.rule_no_consumer_enabled:
            thresholds = {
                "min_ready": cfg.rule_no_consumer_min_ready,
                "for_minutes": cfg.rule_no_consumer_for_minutes,
            }
            params_for = _params_for_rule(resolver, no_consumer_rule.RULE_NAME, thresholds)
            conditions.extend(
                no_consumer_rule.evaluate(poll_result.samples, params_for, poll_result.ts)
            )
            for sample in poll_result.samples:
                if not sample.is_dlq and params_for(sample) is not None:
                    in_scope.add(make_key(no_consumer_rule.RULE_NAME, sample.vhost, sample.name))

        if cfg.rule_high_backlog_enabled:
            thresholds = {
                "threshold": cfg.rule_high_backlog_threshold,
                "for_minutes": cfg.rule_high_backlog_for_minutes,
            }
            params_for = _params_for_rule(resolver, high_backlog_rule.RULE_NAME, thresholds)
            conditions.extend(
                high_backlog_rule.evaluate(poll_result.samples, params_for, poll_result.ts)
            )
            for sample in poll_result.samples:
                if not sample.is_dlq and params_for(sample) is not None:
                    in_scope.add(make_key(high_backlog_rule.RULE_NAME, sample.vhost, sample.name))

        dlq_events = []
        if cfg.rule_dlq_enabled:
            thresholds = {"min_delta": cfg.rule_dlq_min_delta}
            params_for = _params_for_rule(resolver, dlq_growth_rule.RULE_NAME, thresholds)
            dlq_conditions, dlq_events = dlq_growth_rule.evaluate(
                poll_result.samples, poll_result.previous, params_for, poll_result.ts
            )
            conditions.extend(dlq_conditions)
            for sample in poll_result.samples:
                if sample.is_dlq and params_for(sample) is not None:
                    in_scope.add(make_key(dlq_growth_rule.RULE_NAME, sample.vhost, sample.name))

        if cfg.rule_scrape_fail_enabled:
            # cluster-level, not queue-scoped: always in scope so a lingering firing
            # alert resolves via the normal (non-silent) path once scrapes recover.
            in_scope.add(make_key(SCRAPE_FAIL_RULE_NAME, CLUSTER_LABEL, CLUSTER_LABEL))

        if dlq_events:
            await self._dlq_event_repo.insert_batch(dlq_events)

        logger.info(
            "eval ok conditions=%s dlq_events=%s cfg_v=%s overrides=%s",
            len(conditions), len(dlq_events), poll_result.cfg.version, len(overrides),
        )
        return EvaluationResult(
            conditions=conditions, dlq_events=dlq_events, frozen=False,
            in_scope_keys=frozenset(in_scope),
        )

# Code Review: commit 4fc2232 — phase 3 rule engine + DLQ events + overrides

## Scope
`app/rules/**`, `003-dlq-events.sql`, `dlq_event_repo.py`, `poll_run_repo.leading_failure_count`,
`poll_service.py` wiring, `main.py` lifespan wiring, tests. 92/92 tests pass, ruff clean (re-verified).

## Overall Assessment
Implementation matches the phase-03 spec closely: decision table, precedence rules, freeze contract,
and security truncation are all correctly implemented and test-covered. No blocking issues found.
A few informational gaps worth phase-04/05 awareness.

## Findings by focus area

### 1. override_resolver.py sort-key math — correct, no inversion found
`sort_key = (not_exact, -len(pattern), rule_is_none, id)` correctly encodes exact > longer-glob >
rule-specific > all-rules > id, verified against `test_overlapping_patterns_deterministic_across_shuffled_order`
(20 shuffles, single winner). One **gap not covered by precedence or tests**: `vhost` scoping is applied
only as a pre-filter (`override_resolver.py:63`), not folded into `sort_key`. Two overrides with identical
`queue_pattern`/`rule` but one vhost-scoped and one global (`vhost=None`) tie-break purely on `id`, so a
global override could beat a more-specific vhost-scoped one if it happens to have a lower id. Not in the
plan's decision table, so arguably out of scope, but worth a one-line doc/test if vhost-scoped overrides
become common (currently untested combination).

### 2. dlq_growth_rule.py — no overflow risk; one real operational edge case
Python ints are arbitrary precision, so counter "overflow" isn't a concern. However: `queue_state` rows for
a queue that leaves `queue_filter` scope (pattern/exclude change) are **not deleted** — they persist until
retention (`delete_absent_since`). If that queue re-enters scope later while its real RabbitMQ `publish_total`
kept incrementing the whole time (RabbitMQ counters aren't paused by our filtering), the next poll computes
`delta = cur - prev` against a stale baseline, producing one large `dlq_events` row that conflates the entire
exclusion window into a single event. This is a natural extension of the already-accepted "multiple messages
collapse into one event" trade-off (phase-03 Risk table), just larger in magnitude than an ordinary poll gap.
Not a bug against phase-03's spec, but worth flagging for phase 05 (override/filter UI) since operators
toggling a queue's filter could see a surprising large-delta alert. No code change requested.

### 3. scrape_tracker mutation / concurrency — sound
`poll_once()` wraps `_fetch_and_persist` + `rule_engine.evaluate()` inside the same `asyncio.Lock`
(`_single_flight`), and `run_forever()`'s while-loop awaits each `poll_once()` sequentially before sleeping.
`ScrapeFailureTracker.consecutive` is only ever mutated from within that lock. No reentrancy path found —
confirmed no other caller of `poll_once`/`evaluate` in the codebase (grep clean). The comment in
`poll_service.py:3` ("manual trigger in phase 5") is a future risk, not a current one: whoever adds a manual
trigger endpoint must route through the same lock/`poll_once`, not call `RuleEngine.evaluate` directly.

### 4. TYPE_CHECKING circular-import guard — sound, mild layering smell
`engine.py` imports `PollResult` only under `TYPE_CHECKING` and references it as a quoted forward ref in
`evaluate()`'s signature; `poll_service.py` imports `RuleEngine` at runtime. This is the standard, correct
Python pattern for breaking an import cycle without `__future__` annotations tricks — no masking of a real
bug. Mild smell: `app/rules` (should be a pure-ish domain layer) depends on a type from `app/poller`
(orchestration layer), i.e. the dependency direction is inverted relative to the architecture diagram
(`PollResult → engine`, not `engine → poller`). Low priority — moving `PollResult` to a shared module (e.g.
`condition.py` or a new `app/rules/types.py`) would remove the cycle entirely and fix the direction, but
not required now.

### 5. Data leak surface — matches Security Considerations, one spec deviation (non-security)
- `scrape_failure_tracker.py:40` truncates `last_error` to 500 chars — matches spec.
- `poll_run_repo.insert` also truncates `error[:500]` before persisting — consistent.
- `dlq_growth_rule`/`no_consumer_rule`/`high_backlog_rule` annotations carry only counts/vhost/queue name,
  no message bodies — matches "never fetch message bodies" constraint.
- Spec step 3 says override `params` "unknown keys ignored with a debug log"; current merge
  (`{**global_thresholds, **entry.params}` in `override_resolver.py:71`) does **not** filter or log unknown
  keys — it merges everything through. Functionally harmless (rules only `.get()` the keys they know, so a
  typo'd param key is inert) and not a leak, but it's a literal deviation from the spec text and means a typo
  in the Config screen's override JSON (phase 05) fails silently with no debug trail. Low severity — consider
  adding the debug log when phase 05 builds the override editor UI, since that's when operator typos will
  actually occur.

## Contract handoff to phase 04 (queue-left-scope detection)
`EvaluationResult` currently exposes only `conditions: list[Condition]`, `dlq_events`, `frozen: bool` — no
explicit "set of queues evaluated this cycle" or reason codes. This is sufficient for phase 04's stated
contract ("queue leaves scope ⇒ resolve silently") **as long as** phase 04's resolution algorithm is a pure
diff: track open alerts by `dedup_key`, and if a previously-firing `dedup_key` is absent from the current
`conditions` list *and* `frozen is False`, resolve it. All three "leaves scope" cases collapse correctly into
"absent from conditions":
- pattern/filter change ⇒ queue absent from `poll_result.samples` ⇒ no condition emitted.
- override newly `alerts_enabled=false` ⇒ queue still polled/snapshotted (per spec) but `params_for()`
  returns `None` for that rule ⇒ no condition emitted for that dedup_key specifically (other rules for the
  same queue still fire normally if not disabled).
- queue deleted upstream ⇒ absent from `list_queues()` response ⇒ absent from samples ⇒ no condition.

No design change needed for phase 03; flagging so phase 04's implementer builds diff-by-dedup_key rather than
expecting an explicit "reason" field, since none is provided (and none is needed).

## Other notes (not requested, low priority)
- `dlq_event_repo.insert_batch` uses `pool.executemany` outside any explicit transaction; a partial-batch
  failure mid-`executemany` is unlikely to matter here (each row independently valid, CHECK `delta>0` already
  enforced upstream) but if this is later called with much larger batches, revisit.
- `Condition`/`RuleParams` are `@dataclass(frozen=True)` but contain mutable `dict` fields (`labels`,
  `annotations`, `thresholds`) — standard Python frozen-dataclass caveat (immutability is shallow), not
  exploited anywhere observed, no action needed.

## Unresolved Questions
- Should vhost-scoped overrides be folded into `sort_key` precedence, or is pre-filter-only intentional?
  (Not specified in phase-03 decision table; flagging for confirmation before phase 05 UI assumes any
  particular precedence there.)
- Is the "queue re-enters scope after filter exclusion ⇒ one large collapsed dlq_event" behavior acceptable
  as-is, or should `queue_state` rows be deleted (not just retention-aged) when a queue drops out of the
  active filter set on a given cycle?

**Status:** DONE
**Summary:** Phase-03 implementation matches spec (decision table, precedence, freeze contract, security
truncation all verified against code + tests); 92/92 tests pass, ruff clean. No blocking issues. Two low-severity
informational gaps (vhost precedence tie-break, unknown override-param debug log) and one operational edge case
(stale queue_state on filter re-entry causing a large collapsed dlq_event) noted for phase 04/05 awareness.
**Concerns:** None blocking. See "Unresolved Questions" for two items worth a maintainer decision before phase 05.

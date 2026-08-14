# Phase 03 — Rule Engine + DLQ Event Detection + Per-Queue Overrides

## Context Links

- Overview: [plan.md](./plan.md) | Prev: [phase-02](./phase-02-management-api-client-and-storage.md)
- Research: `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md` §1 (DLQ detection), §Common Pitfalls
- Design source of truth: `./visuals/dashboard-mockups.html` → Config screen §3 "Rule cảnh báo" (rule set, thresholds, override table semantics)

## Overview

- **Priority:** P1
- **Status:** Pending
- **Effort:** 5h
- Turn each `PollResult` into (a) a set of **active alert conditions** and (b) **DLQ event rows**, using the **effective runtime config + per-queue overrides** resolved fresh each cycle. Pure evaluation — no notification logic here (phase 04 owns that).

## Key Insights

- **DLQ delta via queue depth is wrong on its own.** If an operator drains/replays the DLQ between polls, depth can stay flat or drop while new messages actually arrived ⇒ missed event. Cumulative `message_stats.publish` is the correct primary signal; depth delta is fallback when the counter is unavailable.
- **Counters reset** when the node/queue restarts (`new < old`). Must be treated as a re-baseline, NOT as a negative or huge delta.
- **First sighting of a queue** must never emit a DLQ event (previous state unknown) — record baseline only. Otherwise the very first poll after deployment spams an alert per DLQ.
- Multiple messages inside one poll interval collapse into one event with `delta = N`. Accepted trade-off of polling (documented, not a bug).
- **The 0-consumer rule needs `for` duration**, but the duration is owned by the alert state machine (phase 04) — the rule only answers "is the condition true right now". Keeps rules pure/testable.
- **Stale data must freeze evaluation.** If a poll fails, do not evaluate — otherwise conditions silently disappear and phase 04 would resolve alerts based on absence of data.
- **Thresholds are now runtime-editable**, so rules must take them as arguments per call — no module-level constants, no caching a threshold across cycles. A threshold lowered in the UI must bite on the very next cycle.
- **Per-queue overrides are resolved per (queue, rule), and "alerts disabled" is an override too.** A disabled queue must produce no condition at all — not a suppressed notification — otherwise the alerts table fills with rows nobody wants.
- **Overrides are glob patterns and can overlap** (`ops.*` and `ops.heartbeat` both match). Precedence must be deterministic or behaviour becomes a coin flip: exact name > longer pattern > rule-specific > all-rules. Tie-break by `id` for total ordering.
- **Lowering a threshold mid-flight can fire immediately** (a queue already violating for 10m with the threshold cut from 10m to 2m goes straight to firing). This is intended; call it out in the UI copy rather than adding grace logic.

## Requirements

**Functional**
- `no_consumer_backlog`: `consumers == 0 AND messages_ready >= min_ready` ⇒ active condition (dedup key `no_consumer_backlog:{vhost}:{queue}`).
- `dlq_growth`: for `is_dlq` queues, detect new arrivals vs previous state, emit when `delta >= rule_dlq_min_delta` ⇒ insert `dlq_events` row + active condition (dedup key `dlq_growth:{vhost}:{queue}`).
- `monitor_scrape_failed`: `rule_scrape_fail_after` consecutive failed polls ⇒ active condition (dedup key `monitor_scrape_failed:cluster`).
- `high_backlog` (**default OFF**, from approved mockup): `messages_ready > threshold` regardless of consumer count ⇒ active condition (dedup key `high_backlog:{vhost}:{queue}`). Reuses the state-alert machinery; `for` duration handled by phase 04.
- Rules individually toggleable at runtime; thresholds read from `EffectiveConfig` each cycle.
- **Per-queue overrides** applied before evaluation: `alerts_enabled=false` ⇒ queue skipped entirely (for the matching rule, or all rules when `rule IS NULL`); `params` ⇒ per-queue threshold substitution (e.g. `for_minutes`, `min_ready`).
- Each condition carries `labels` (vhost, queue, rule) + `annotations` (human summary, current values, `override_applied` flag) for message rendering.

**Non-functional**
- Rules are pure functions over `(samples, previous_state, effective_thresholds)` → deterministic, no I/O, fully unit-testable with fixture data.
- Override resolution for 500 queues × 4 rules <20ms (precompile globs once per cycle, not per sample).
- Evaluation for 500 queues <50ms.

## Architecture

```
PollResult(ok, cfg, samples, previous)
   │
   ├─ ok == False ──► failure_tracker.record_failure()
   │                     └─ consecutive >= cfg.rule_scrape_fail_after ⇒ [Condition(monitor_scrape_failed)]
   │                     (no other rules evaluated — evaluation FROZEN)
   │
   └─ ok == True ───► failure_tracker.reset()
        │
        ├─ override_resolver.build(overrides)  ── precompiled globs, ordered by specificity
        │      └─ for each (sample, rule) → RuleParams(enabled, thresholds…) ⊕ queue override
        │
        ├─ no_consumer_rule.evaluate(samples, params)       ─┐
        ├─ high_backlog_rule.evaluate(samples, params)       │
        ├─ dlq_growth_rule.evaluate(samples, previous, params)├─► list[Condition]
        │     └─ side output: list[DlqEvent] ─► dlq_repo.insert_batch()
        └─ (rules disabled globally or per-queue are skipped)┘
                                                            ▼
                                          EvaluationResult(conditions, dlq_events, frozen: bool)
                                                            └─► phase 04 state machine
```

`Condition` = `{dedup_key, rule, severity, vhost, queue, labels: dict, annotations: dict, observed_at}`.
`RuleParams` = per-(queue, rule) resolved settings; the rules never see raw config or the override table.

## Related Code Files

**Create**
- `app/rules/condition.py` — `Condition` + `EvaluationResult` + `RuleParams` dataclasses
- `app/rules/override_resolver.py` — precompile override globs, resolve `RuleParams` per (queue, rule) with deterministic precedence
- `app/rules/no_consumer_rule.py`
- `app/rules/high_backlog_rule.py` — optional rule, default disabled
- `app/rules/dlq_growth_rule.py` — delta logic + `DlqEvent`
- `app/rules/scrape_failure_tracker.py` — consecutive-failure counter (in-memory, seeded from `poll_runs` at startup)
- `app/rules/engine.py` — orchestrates enabled rules, returns `EvaluationResult`
- `app/db/migrations/003-dlq-events.sql`
- `app/db/repositories/dlq_event_repo.py` — `insert_batch`, `list_recent`, `daily_counts`
- `tests/test_no_consumer_rule.py`, `tests/test_high_backlog_rule.py`, `tests/test_dlq_growth_rule.py`, `tests/test_override_resolver.py`, `tests/test_scrape_failure_tracker.py`, `tests/test_rule_engine.py`

**Modify**
- `app/poller/poll_service.py` — after persisting, load overrides + call `engine.evaluate(...)`; expose `last_evaluation`.
- `app/main.py` — construct engine in lifespan, inject into poll service.

## Implementation Steps

1. **Migration `003-dlq-events.sql`:**
   ```sql
   CREATE TABLE dlq_events (
     id bigserial PRIMARY KEY,
     ts timestamptz NOT NULL,
     vhost text NOT NULL,
     queue text NOT NULL,
     delta bigint NOT NULL CHECK (delta > 0),
     total_messages bigint NOT NULL,
     detect_method text NOT NULL   -- 'publish_counter' | 'depth_delta'
   );
   CREATE INDEX ON dlq_events (ts DESC);
   CREATE INDEX ON dlq_events (vhost, queue, ts DESC);
   ```
2. **`condition.py`** — frozen dataclasses; `Condition.dedup_key` built by helper `make_key(rule, vhost, queue)`; severity enum-ish strings `warning|critical`.
3. **`override_resolver.py`** — `build(overrides) -> Resolver` precompiles `(vhost, glob, rule)` tuples sorted by specificity: exact-name match first, then longer `queue_pattern`, then rule-specific over `rule IS NULL`, tie-break `id ASC`. `Resolver.params_for(sample, rule, cfg) -> RuleParams | None`; returns `None` when `alerts_enabled=false` (queue skipped, no condition emitted). `params` JSON keys merge over the global threshold values; unknown keys ignored with a debug log.
4. **`no_consumer_rule.py`** — `evaluate(samples, params_for) -> list[Condition]`; skip DLQ queues? **No** — a DLQ with no consumer is normal; explicitly exclude `is_dlq` samples from this rule to avoid permanent noise (DLQs usually have zero consumers by design). Annotations: `messages_ready`, `messages`, `consumers`, `for_minutes` (effective, post-override), `override_applied`.
5. **`high_backlog_rule.py`** — `messages_ready > threshold` on non-DLQ samples; default disabled; same annotation shape. ~20 LOC reusing the state-alert lifecycle — no new machinery.
6. **`dlq_growth_rule.py`** — decision table per DLQ sample (emit only when resulting `delta >= min_delta`):

   | previous | publish counters | outcome |
   |---|---|---|
   | none (first sight) | any | baseline only, **no event** |
   | present | prev.publish_total is not None AND cur is not None AND cur > prev | event, `delta = cur - prev`, method `publish_counter` |
   | present | cur < prev (reset) | re-baseline, **no event**, log info |
   | present | cur == prev | no event |
   | present | either counter is None | fallback: `delta = cur.messages - prev.messages` if > 0 ⇒ event, method `depth_delta`; else no event |

   Returns `(conditions, dlq_events)`. Condition annotations: `delta`, `total_messages`, `method`.
7. **`scrape_failure_tracker.py`** — `record_failure(error)` / `record_success()`; `consecutive` counter; emits condition when `consecutive >= threshold` (threshold from cfg each call) with annotation `last_error`, `consecutive`. Seed counter at startup from trailing `poll_runs` rows so a restart-loop doesn't reset the count each boot.
8. **`engine.py`** — `evaluate(poll_result, overrides) -> EvaluationResult`; if `not poll_result.ok` ⇒ `frozen=True`, conditions = only scrape-failure condition (if triggered). Build the resolver once per cycle. Respect global + per-queue enable flags. Persist `dlq_events` via repo (only place in this phase doing I/O — keep in engine, not in the rules).
9. **Wire into poll service**; load overrides via `override_repo.list_all()` each cycle (small table, no cache-invalidation problem); log a one-line summary: `eval ok=… conditions=N dlq_events=M frozen=… cfg_v=… overrides=K`.
10. **Tests** (table-driven):
   - no_consumer: consumers=0/ready=0 ⇒ none; consumers=0/ready=5 ⇒ one; consumers=1/ready=999 ⇒ none; DLQ sample ⇒ never.
   - high_backlog: disabled by default ⇒ none; enabled + over threshold ⇒ one; DLQ sample ⇒ never.
   - dlq_growth: all six rows of the decision table above; verify `delta`, `detect_method`, and `min_delta` suppression (delta=1 with min_delta=2 ⇒ event row? **no event, no condition**).
   - override_resolver: exact beats glob; longer glob beats shorter; rule-specific beats all-rules; `alerts_enabled=false` ⇒ queue produces zero conditions; `params.for_minutes` overrides global; overlapping patterns resolve identically across 100 shuffled input orders (determinism test).
   - tracker: threshold boundary (N-1 ⇒ no condition, N ⇒ condition), reset on success.
   - engine: failed poll ⇒ frozen, no queue conditions; globally disabled rule ⇒ skipped; threshold changed between two cycles ⇒ second cycle uses the new value.

## Todo List

- [ ] `003-dlq-events.sql` migration
- [ ] `condition.py` dataclasses (`Condition`, `RuleParams`) + dedup key helper
- [ ] `override_resolver.py` with deterministic precedence + disable support
- [ ] `no_consumer_rule.py` (DLQs excluded, thresholds injected)
- [ ] `high_backlog_rule.py` (default off)
- [ ] `dlq_growth_rule.py` incl. counter-reset + first-sight + fallback + `min_delta`
- [ ] `scrape_failure_tracker.py` seeded from `poll_runs`
- [ ] `engine.py` orchestration + freeze-on-failure + per-cycle resolver
- [ ] `dlq_event_repo.py`
- [ ] Wire into poll service, log cycle summary
- [ ] Table-driven unit tests for every branch
- [ ] Manual verify: publish to `demo.dlq` on dev RabbitMQ ⇒ exactly one event row per publish batch

## Success Criteria

- Publishing 3 messages to `demo.dlq` between two polls ⇒ exactly **one** `dlq_events` row with `delta=3`, `detect_method='publish_counter'`.
- Draining `demo.dlq` then publishing 1 more ⇒ new event with `delta=1` (proves counter beats depth delta).
- Restarting the RabbitMQ container ⇒ **no** event emitted on the first poll after restart (counter reset handled).
- First poll after a fresh deploy with pre-existing DLQ backlog ⇒ zero events.
- Queue with 5 ready messages and 0 consumers ⇒ condition present every cycle; adding a consumer ⇒ condition disappears next cycle.
- Stopping RabbitMQ for 3 polls ⇒ `frozen=True`, only `monitor_scrape_failed` condition, no queue conditions.
- Unit test branch coverage of `dlq_growth_rule` and `override_resolver` = 100%.
- Override `queue_pattern='ops.heartbeat', rule=NULL, alerts_enabled=false` ⇒ that queue produces **zero** conditions for every rule while still being polled and snapshotted.
- Override `queue_pattern='etc.transaction.sync', rule='no_consumer_backlog', params={"for_minutes":2}` ⇒ that queue's condition annotation shows `for_minutes=2, override_applied=true`, others show the global value.
- Changing `rule_no_consumer_for_minutes` in `app_config` ⇒ effective on the next cycle without restart.
- Two overlapping overrides (`ops.*` and `ops.heartbeat`) ⇒ the exact-name one wins, and the result is identical across shuffled DB row orders.

## Risk Assessment

| Risk | L×I | Mitigation |
|---|---|---|
| False DLQ events on deploy/restart | High×High | First-sight baseline rule + persisted `queue_state` + counter-reset branch; each has a dedicated test |
| Missed DLQ events when DLQ is drained | Med×High | `publish` counter as primary signal, depth delta only as fallback |
| Alert storm from DLQs having 0 consumers | High×Med | `no_consumer_rule` excludes `is_dlq` samples by design |
| Stale data ⇒ phantom "resolved" | Med×High | `frozen` flag; phase 04 must skip resolution when frozen (contract stated here + asserted in phase 04 tests) |
| Multiple messages collapsed into one event | High×Low | Documented behaviour; `delta` carries the count; not a correctness issue for alerting |
| Rule config drift between env and code defaults | Low×Med | Rules receive config values as explicit args; no module-level config reads |
| Overlapping overrides ⇒ non-deterministic behaviour | Med×High | Total ordering (exact > longer glob > rule-specific > all-rules > id) + shuffled-input determinism test |
| Operator disables alerts on a queue and forgets | Med×Med | `alerts_enabled=false` rows listed prominently on the Config screen with a `note` field; considered a feature, not silent suppression |
| Threshold lowered ⇒ instant alert burst | Med×Med | Intended behaviour; UI copy states "applies from the next cycle"; batch window collapses the burst into one message |
| Rules read config directly ⇒ mid-cycle drift | Low×Med | `EffectiveConfig` arrives via `PollResult`; rules take `RuleParams` only — no imports of config in rule modules (enforced in review) |
| `high_backlog` adds noise if enabled carelessly | Low×Med | Default OFF; same `for` duration machinery; documented as opt-in |

**Rollback:** revert commit; `DROP TABLE dlq_events;` — phase 02 poller keeps working standalone. `queue_rule_overrides` can be emptied (`DELETE FROM queue_rule_overrides`) to fall back to global thresholds without code changes.

## Security Considerations

- Never fetch message bodies (`/api/queues/.../get` is destructive) — only counts/metadata are stored, so no payload PII enters Postgres.
- Queue names may reveal business topology ⇒ they appear in `dlq_events` and later in alerts; dashboard auth (phase 05) and Telegram chat scoping are the controls.
- `poll_runs.error` / `last_error` annotations truncated before being surfaced to alerts.

## Next Steps

- Blocks: phase 04 (consumes `EvaluationResult`), phase 05 (Config screen edits `queue_rule_overrides` and previews matching).
- Contract for phase 04: `frozen=True` ⇒ do not transition firing→resolved.
- Contract for phase 04: a queue that leaves scope (patterns changed, override disabled, queue deleted) stops producing conditions ⇒ its active alerts must be resolved **silently**, not left firing forever.
- Contract for phase 05: reuse `override_resolver` + `queue_filter` for the "matched queues preview" — no second matching implementation.

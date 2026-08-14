# Phase 04 — Alert Engine (dedup / state machine / batching) + Telegram

## Context Links

- Overview: [plan.md](./plan.md) | Prev: [phase-03](./phase-03-rule-engine-and-dlq-events.md)
- Research: `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md` §3 (dedup/batch patterns), §Pitfalls (Telegram rate limit)
- Design source of truth: `./visuals/dashboard-mockups.html` → Alerts screen (Telegram message preview panel — message format must match) + Config §4 "Kênh cảnh báo & chống spam"
- Docs: https://core.telegram.org/bots/api#sendmessage

## Overview

- **Priority:** P1 (the actual product value)
- **Status:** Pending
- **Effort:** 7.5h
- Consume `EvaluationResult` → maintain durable alert lifecycle (`pending → firing → resolved`) with dedup keys → batch notifications into few Telegram messages, rate-limited, with repeat interval and resolved notices.

## Key Insights

- **Two alert kinds need different lifecycles.** `no_consumer_backlog` / `monitor_scrape_failed` are **state** alerts (condition true across cycles ⇒ `for` duration + resolved notice). `dlq_growth` is an **event** alert (true for a single cycle) — with a `for` duration it would *never* fire, and with a resolved notice it would double the message volume. Model this explicitly as `RuleSpec.kind`.
- **Alert state must live in Postgres, not memory.** Restart with in-memory state ⇒ re-notify everything already firing.
- **Never resolve on stale data.** If `EvaluationResult.frozen` (poll failed), skip the resolution pass entirely (contract from phase 03).
- **`for` duration is the anti-flap device**; `repeat_interval` is the anti-fatigue device; `batch window` is the anti-spam/rate-limit device. All three are needed — they solve different problems.
- **Telegram limits:** ~20 msg/min to a group, 4096 chars/message, HTTP 429 carries `parameters.retry_after`. Batching alone usually keeps us under, but a token bucket + 429 honoring is required for correctness.
- **Failed sends must not advance `last_notified_at`** — otherwise a transient Telegram outage silently swallows an alert until the repeat interval elapses.
- **Anti-spam knobs are runtime-editable now** (batch window, repeat interval, send-resolved, chat id, enable toggles). They must be read from `EffectiveConfig` per flush/reconcile, not captured at construction — otherwise a UI change needs a restart, defeating the whole Config screen.
- **Batch window changes mid-flight**: the flusher compares "age of oldest buffered item" against the *current* window value, so shortening it flushes sooner immediately, lengthening it delays the pending batch. No timer to cancel; simplest correct behaviour.
- **Bot token stays env-only, chat id is DB-editable.** Consequence: a changed chat id must not require a restart, and the "send test message" button must use the *unsaved* chat id the operator typed — otherwise they cannot validate before saving.
- **Test-send is an abuse vector** (unauthenticated-ish button that hits Telegram). Needs auth + a cooldown, and it must bypass the batch queue while still respecting the rate limiter.
- **Queues leaving scope must resolve silently** (contract from phase 03): patterns edited, override disabled, or queue deleted ⇒ condition vanishes ⇒ resolve without a notification, otherwise editing config produces a wave of "RESOLVED" spam.

## Requirements

**Functional**
- Dedup key = `{rule}:{vhost}:{queue}` (or `{rule}:cluster`). At most one non-resolved alert per key (enforced by a partial unique index, not just app logic).
- State alerts: condition true ⇒ `pending(first_seen)`; sustained ≥ `for` ⇒ `firing` + notify; condition false for `alert_resolve_grace_cycles` cycles ⇒ `resolved` + notify (if `alert_send_resolved`).
- Event alerts (DLQ): condition ⇒ `firing` immediately + notify; accumulate `delta` into the existing alert if still firing; quiet for `dlq_resolve_after_minutes` (default 30) ⇒ `resolved` **silently**.
- Firing alerts un-resolved for `alert_repeat_interval_minutes` ⇒ repeat notification.
- Notifications produced within `alert_batch_window_seconds` are merged into ONE message per channel, grouped by kind (FIRING / RESOLVED) then by rule.
- Every send attempt (success or failure) recorded in `alert_notifications`.
- On startup: reconcile — any `firing` alert with `last_notified_at IS NULL` is queued for notification.
- **All anti-spam settings + channel enable/chat-id read from `EffectiveConfig` at use time** (no restart needed after a Config screen save).
- **Silent resolution** when a condition disappears because the queue left scope (config/override/deletion) rather than because it recovered: mark resolved, no notification. Distinguished by `queue not in current sample set OR override disabled` vs `queue present and healthy`.
- **`send_test(channel, overrides)` API** used by the Config screen: sends a fixed sample message immediately (bypasses the batch buffer, still rate-limited), accepts an unsaved chat id / recipients so settings can be validated before saving, records the attempt + timestamp for the "last test message" label in the mockup.

**Non-functional**
- Channel interface abstract enough that phase 06 SMTP is a drop-in (`AlertChannel.send(text) -> None`, raises on failure).
- ≤20 Telegram messages/min enforced client-side; 429 `retry_after` honored.
- Pending notification buffer bounded (500); overflow drops oldest with a warning + counter (prevents OOM during a long outage).

## Architecture

```
EvaluationResult(conditions, frozen)
        │
        ▼
  AlertStateMachine.reconcile(conditions, frozen, now)      [transactional, per cycle]
        │  ┌ new key        → INSERT pending (state alerts) / INSERT firing (event alerts)
        │  ├ pending & aged → UPDATE firing        → emit Notification(FIRING)
        │  ├ firing & stale-notified → emit Notification(REPEAT)
        │  ├ event alert re-triggered → accumulate delta, maybe REPEAT
        │  ├ missing & grace exceeded & !frozen → UPDATE resolved → emit Notification(RESOLVED)
        │  └ pending & missing → DELETE (never notified ⇒ never mention)
        ▼
  NotificationDispatcher (asyncio.Queue, bounded)
        │  buffers; flush when (age of oldest ≥ batch_window) OR (count ≥ 20)
        ▼
  message_formatter.render(batch) → text blocks (split at 4096)
        ▼
  for each enabled channel: RateLimiter.acquire() → channel.send(text)
        │  success → alert_notifications(status='sent'), alerts.last_notified_at=now, notify_count++
        └  failure (3 retries, backoff 1/3/9s) → alert_notifications(status='failed', error)
                                                 last_notified_at UNCHANGED ⇒ retried next cycle
```

## Related Code Files

**Create**
- `app/db/migrations/004-alerts.sql`
- `app/db/repositories/alert_repo.py` — `load_active()`, `upsert_pending()`, `mark_firing()`, `mark_resolved()`, `accumulate_event()`, `touch_notified()`, `list_history()`
- `app/db/repositories/notification_repo.py` — `insert()`, `list_recent()`
- `app/alerts/rule_spec.py` — per-rule lifecycle config (`kind`, `for_seconds`, `send_resolved`, `severity`, `resolve_after_seconds`)
- `app/alerts/state_machine.py` — `reconcile()` (pure decisions + repo calls, no channel knowledge)
- `app/alerts/notification.py` — `Notification` dataclass (kind, alert rows, rendered fields)
- `app/alerts/dispatcher.py` — bounded queue, batch window flusher task, retry, persistence
- `app/alerts/message_formatter.py` — batch → text, HTML-escaped, 4096 split, VN-time display
- `app/alerts/rate_limiter.py` — token bucket (`max_per_min`, min 3s spacing)
- `app/alerts/channels/base.py` — `AlertChannel` protocol (`send(text, target_overrides=None)`)
- `app/alerts/channels/telegram_channel.py`
- `app/alerts/test_sender.py` — `send_test(channel, overrides, actor)` + 30s cooldown per channel
- `tests/test_alert_state_machine.py`, `tests/test_dispatcher_batching.py`, `tests/test_message_formatter.py`, `tests/test_rate_limiter.py`, `tests/test_telegram_channel.py`, `tests/test_test_sender.py`

**Modify**
- `app/config/runtime_model.py` — confirm `dlq_resolve_after_minutes` present (declared in phase 02); no new env keys.
- `app/poller/poll_service.py` — after evaluation, `await state_machine.reconcile(..., cfg)`.
- `app/main.py` — build dispatcher + channels; start flusher task; startup reconciliation.

## Implementation Steps

1. **Migration `004-alerts.sql`:**
   ```sql
   CREATE TABLE alerts (
     id bigserial PRIMARY KEY,
     dedup_key text NOT NULL,
     rule text NOT NULL,
     vhost text, queue text,
     state text NOT NULL,                 -- pending | firing | resolved
     severity text NOT NULL DEFAULT 'warning',
     first_seen timestamptz NOT NULL,
     started_at timestamptz,              -- entered firing
     last_seen timestamptz NOT NULL,      -- last cycle condition was true
     resolved_at timestamptz,
     last_notified_at timestamptz,
     notify_count int NOT NULL DEFAULT 0,
     event_total bigint NOT NULL DEFAULT 0,  -- accumulated DLQ delta
     labels jsonb NOT NULL DEFAULT '{}'::jsonb,
     annotations jsonb NOT NULL DEFAULT '{}'::jsonb
   );
   CREATE UNIQUE INDEX alerts_active_key ON alerts (dedup_key) WHERE state <> 'resolved';
   CREATE INDEX ON alerts (state, last_seen DESC);
   CREATE INDEX ON alerts (rule, first_seen DESC);

   CREATE TABLE alert_notifications (
     id bigserial PRIMARY KEY,
     ts timestamptz NOT NULL,
     channel text NOT NULL,               -- telegram | email
     kind text NOT NULL,                  -- firing | repeat | resolved | test
     alert_ids bigint[] NOT NULL,         -- empty array for test sends
     status text NOT NULL,                -- sent | failed
     error text,
     preview text                         -- first 500 chars of message
   );
   CREATE INDEX ON alert_notifications (ts DESC);
   CREATE INDEX ON alert_notifications (channel, kind, ts DESC);  -- "last test message" lookup
   ```
2. **`rule_spec.py`** — registry built from `EffectiveConfig` **per call** (`specs_for(cfg)`), not cached at import:
   | rule | kind | for | send_resolved | resolve_after | severity |
   |---|---|---|---|---|---|
   | `no_consumer_backlog` | state | `rule_no_consumer_for_minutes` (per-queue override may lower it) | yes | grace cycles | warning |
   | `high_backlog` | state | `rule_high_backlog_for_minutes` | yes | grace cycles | warning |
   | `dlq_growth` | event | 0 | **no** | `dlq_resolve_after_minutes` quiet | critical |
   | `monitor_scrape_failed` | state | 0 (threshold already in tracker) | yes | grace cycles | critical |
   Per-queue `for_minutes` arrives on the `Condition` annotations (resolved in phase 03); the state machine prefers the condition's effective value over the global spec.
3. **`state_machine.reconcile(conditions, frozen, now, cfg, in_scope_keys)`** — load active alerts keyed by dedup_key in one query; build the transition list; apply all writes in a single transaction; return `list[Notification]`. Explicit branches per the diagram above. `pending` alerts that disappear are DELETEd (never notified ⇒ never mentioned in a resolved message). **Scope check:** an active alert whose queue is absent from `in_scope_keys` (patterns changed / override disabled / queue deleted) is resolved with `notify=False` — silent.
4. **`dispatcher.py`** — `enqueue(notifications)`; background `flusher()`: sleep-poll every 1s, flush when oldest item age ≥ `cfg.alert_batch_window_seconds` (**re-read each tick**) or queue length ≥ 20. Flush = group by kind → format → for each **currently enabled** channel: rate-limit, send with retry (1s/3s/9s), persist `alert_notifications`, on success `alert_repo.touch_notified(ids, now)`. Bounded `maxsize=500`, drop-oldest on overflow with `WARNING` log. Repeat/resolved gating also reads the live `cfg` (`alert_repeat_interval_minutes`, `alert_send_resolved`).
5. **`message_formatter.py`** — output shape:
   ```
   🔴 FIRING · 3 alerts · 2026-08-14 11:20 (+07)

   [no_consumer_backlog] backlog without consumers
   • /  orders.sync — ready=1240, consumers=0, for 12m
   • /  billing.in  — ready=87,  consumers=0, for 11m

   [dlq_growth] new messages in DLQ
   • /  orders.sync.dlq — +3 (total 14)
   ```
   Resolved block uses ✅ and lists key + duration. HTML-escape queue names (`&<>`); split >4096 chars on block boundaries; timestamps rendered in `display_timezone`. **Must match the Telegram preview panel on the mockup's Alerts screen** — that panel is the agreed wording.
6. **`rate_limiter.py`** — async token bucket: capacity `telegram_max_msg_per_min` (env, not DB — it is a protocol limit, not a preference), refill per 60s, plus min 3s spacing; `await acquire()`. Injectable clock for tests.
7. **`telegram_channel.py`** — `POST /bot{token}/sendMessage` with `{chat_id, text, parse_mode:"HTML", disable_web_page_preview:true}`; token from env `Settings`, `chat_id` from `EffectiveConfig` (or `target_overrides` for a test send); on 429 read `parameters.retry_after` and sleep before retry; non-2xx ⇒ raise `ChannelSendError(status, description)`; token never logged.
8. **`test_sender.py`** — `send_test(channel, overrides, actor)`: builds a fixed sample alert message clearly marked as a test, validates the target (chat id / recipients) is non-empty, acquires the rate limiter, sends, writes `alert_notifications(kind='test', alert_ids='{}')`, returns latency + error. Cooldown 30s per channel (in-memory) ⇒ `429 TooManyRequests` to the caller. Never queued/batched.
9. **Startup reconciliation** in lifespan: `SELECT ... WHERE state='firing' AND last_notified_at IS NULL` ⇒ enqueue FIRING notifications.
10. **Tests**
   - state machine (fake clock, in-memory repo): pending→firing at exactly `for`; pending disappears ⇒ no notification; firing persists ⇒ repeat only after `repeat_interval`; resolved after grace; `frozen=True` ⇒ zero resolutions; event alert fires on cycle 1, accumulates on cycle 2, silently resolves after quiet period; restart (reload from repo) ⇒ no duplicate FIRING; **out-of-scope queue ⇒ resolved with no notification**; **per-queue `for_minutes=2` from the condition beats the global 10m**.
   - dispatcher: 5 notifications inside the window ⇒ 1 send; send failure ⇒ `alert_notifications.status='failed'` and `last_notified_at` unchanged; overflow drops oldest; **batch window shortened mid-buffer ⇒ flushes on the next tick**; **`telegram_enabled` flipped false ⇒ no send, no crash**; **`alert_send_resolved` false ⇒ resolved notifications dropped**.
   - formatter: >4096 chars splits; `<script>` in queue name escaped; grouping order stable.
   - rate limiter: 25 sends in a minute ⇒ ≥1 delayed (fake clock).
   - telegram channel via `MockTransport`: 200 ok, 429 with retry_after honored, 400 raises; `target_overrides` chat id used instead of config.
   - test sender: cooldown blocks the 2nd call within 30s; empty chat id ⇒ validation error before any HTTP call; failure recorded as `kind='test', status='failed'`.
11. Manual verify against dev stack with a real bot token in `.env` (not committed): stop a consumer, watch one batched message arrive; flip batch window/chat id in `app_config` and confirm the change applies with no restart.

## Todo List

- [ ] `004-alerts.sql` incl. partial unique index (renumbered after phase 02/03 migrations)
- [ ] `alert_repo.py` + `notification_repo.py` (incl. `last_test_at(channel)`)
- [ ] `rule_spec.py` lifecycle registry built per-call from `EffectiveConfig`
- [ ] `state_machine.py` transactional reconcile + silent out-of-scope resolution + per-queue `for`
- [ ] `dispatcher.py` bounded queue + batch flusher (live cfg) + retry
- [ ] `message_formatter.py` (escape, split, VN time) matching mockup preview
- [ ] `rate_limiter.py` token bucket
- [ ] `channels/base.py` + `telegram_channel.py` (429 handling, target overrides)
- [ ] `test_sender.py` with cooldown + audit row
- [ ] Startup reconciliation of un-notified firing alerts
- [ ] Full unit test suite w/ fake clock
- [ ] Manual end-to-end against dev RabbitMQ + real bot, incl. live config change

## Success Criteria

- Queue with backlog + 0 consumers for `for_minutes` ⇒ exactly **one** Telegram message; not repeated for `repeat_interval`; then exactly one repeat.
- Adding a consumer ⇒ one ✅ RESOLVED message; `alerts.state='resolved'`, `resolved_at` set.
- Backlog condition flapping for less than `for_minutes` ⇒ **zero** messages sent.
- 5 queues breaking simultaneously ⇒ 1 message listing 5 lines (not 5 messages).
- 3 DLQ publish bursts across cycles ⇒ first burst notifies, subsequent bursts accumulate into `event_total` without a new message until `repeat_interval`.
- Killing RabbitMQ ⇒ `monitor_scrape_failed` fires after N polls; **no** resolved messages for the queue alerts (freeze respected).
- Service restart while an alert is firing ⇒ no duplicate notification.
- Telegram unreachable ⇒ `alert_notifications.status='failed'` rows, retry on next cycle, process healthy.
- `SELECT count(*) FROM alerts WHERE state<>'resolved' GROUP BY dedup_key HAVING count(*)>1` returns 0 rows.
- Changing batch window / repeat interval / send-resolved / chat id in `app_config` ⇒ effective **without restart**, verified live.
- Removing a queue from the include patterns while it has a firing alert ⇒ alert resolved, **no message sent**.
- Per-queue override `for_minutes=2` ⇒ that queue fires at 2m while others still wait the global 10m.
- "Send test message" ⇒ one Telegram message + an `alert_notifications` row with `kind='test'`; a second click within 30s is rejected with 429.
- Test send with an unsaved chat id ⇒ delivered to that chat, config unchanged.

## Risk Assessment

| Risk | L×I | Mitigation |
|---|---|---|
| Alert storm ⇒ Telegram 429 / ban | Med×High | Batch window + token bucket + `retry_after` honoring + bounded queue |
| Duplicate alerts (two rows same key) | Med×High | Partial unique index at DB level, not just app logic |
| Duplicate notifications after restart | Med×Med | State persisted; startup reconciliation only for `last_notified_at IS NULL` |
| Event alert (DLQ) never fires due to `for` | High×High | Explicit `kind=event` lifecycle, tested |
| DLQ resolved-spam doubling volume | Med×Med | `send_resolved=false` for event alerts |
| Transient Telegram failure swallows alert | Med×High | `last_notified_at` untouched on failure ⇒ natural retry; failure row persisted |
| Flapping condition ⇒ notification churn | Med×Med | `for` duration + `alert_resolve_grace_cycles` |
| Clock/timezone confusion in messages | Med×Low | Store UTC, render in `display_timezone` with explicit `(+07)` suffix |
| Long outage ⇒ unbounded pending buffer | Low×Med | `maxsize=500`, drop-oldest + warning counter |
| Config edit ⇒ wave of false RESOLVED messages | Med×High | Out-of-scope resolution is silent (`notify=False`); dedicated state-machine test |
| Settings captured at construction ⇒ UI change needs restart | Med×Med | Dispatcher/state machine read `EffectiveConfig` at use time; test flips a value between two flushes |
| Test-send button abused to spam the group | Med×Med | Auth required (phase 05) + 30s per-channel cooldown + shared rate limiter |
| Operator sets `alert_send_resolved=false` and misses recoveries | Low×Med | Dashboard alert history still shows resolution; UI copy notes the trade-off |

**Rollback:** set `TELEGRAM_ENABLED=false` (alerts still recorded in DB, no sends) — no code revert needed. Full revert: revert commit + `DROP TABLE alerts, alert_notifications;`.

## Security Considerations

- Bot token only from env; redacted in logs, never written to `app_config`, never written to `alert_notifications.preview`.
- `send_test` accepts a chat id / recipient override from the UI ⇒ it is an outbound-message primitive; must require dashboard auth, enforce the cooldown, and log `actor`.
- Alert text contains queue names/counts only — no message payloads (guaranteed by phase 03 scope).
- Telegram chat must be a private group with the bot; document that anyone in the chat sees queue topology.
- `preview` truncated to 500 chars; `error` truncated to 500 chars.
- Outbound HTTPS to `api.telegram.org` only; verify TLS (no `verify=False` for Telegram).

## Next Steps

- Blocks: phase 05 (dashboard reads `alerts` + `alert_notifications`, Config screen calls `send_test`), phase 06 (SMTP channel implements the same `AlertChannel` + `send_test`).
- Confirm unresolved Q6 (egress to api.telegram.org) **before** starting — if blocked, swap SMTP into this phase.

# System Architecture

**Updated:** 2026-08-14 · Phase 6 (all phases complete; SMTP + Docker + docs shipped)

```
                        ┌──────────────────────────────────────────────┐
                        │  bio-queue-monitor (FastAPI, single service) │
┌────────────────┐      │                                              │
│ RabbitMQ cloud │◄─────┤  poller (30–60s) ── Management HTTP API      │
│ /api/queues    │      │     │                                        │
│ (mgmt API)     │      │     ▼                                        │
└────────────────┘      │  rule engine ─► alert engine ─► Telegram/SMTP (concurrent, per-channel) │
                        │     │               │                        │
                        │     ▼               ▼                        │
                        │  PostgreSQL (snapshots, dlq_events, alerts,  │
                        │              runtime config)                 │
                        │     ▲                                        │
                        │  dashboard (Jinja2) + JSON API + /healthz    │
                        └──────────────────────────────────────────────┘
```

## Modules (app/)

| File | Responsibility | Phase |
|---|---|---|
| `config/settings.py` | `Settings` (env/.env, validated, cached); secrets env-only via SecretStr | 1 |
| `config/runtime_model.py` | `RuntimeConfig` (DB-editable, structurally secret-free) + `EffectiveConfig` snapshot | 2 |
| `config/config_service.py` | env defaults ⊕ DB overlay, optimistic versioning, degrade-not-crash | 2 |
| `logging_setup.py` | UTC structured logging + secret redaction (keys, SecretStr, URL userinfo) | 1 |
| `db/migrate.py` + `db/migrations/*.sql` | versioned idempotent migration runner | 2 |
| `db/repositories/*` | asyncpg repos: snapshots, queue_state, poll_runs, app_config, overrides | 2 |
| `rabbitmq/mgmt_client.py` | Management API client: %2F encoding, columns=, pagination, typed errors | 2 |
| `rabbitmq/queue_sample.py` + `queue_filter.py` | defensive payload mapping; glob/exact selection + DLQ flagging | 2 |
| `poller/poll_service.py` | poll loop, advisory lock, single-flight, `PollResult` seam for rules | 2 |
| `poller/retention_service.py` | daily snapshot/state retention cleanup | 2 |
| `rules/condition.py` | `Condition`/`RuleParams`/`EvaluationResult`/`DlqEvent` pure dataclasses | 3 |
| `rules/override_resolver.py` | per-queue override precedence (exact > longer glob > rule-specific > id) | 3 |
| `rules/no_consumer_rule.py`, `high_backlog_rule.py` | state-alert conditions (ready>0 & 0 consumers; optional backlog threshold) | 3 |
| `rules/dlq_growth_rule.py` | DLQ arrival detection: publish-counter primary, depth-delta fallback | 3 |
| `rules/scrape_failure_tracker.py` | consecutive poll-failure counter, seeded from `poll_runs` at boot | 3 |
| `rules/engine.py` | orchestrates enabled rules per cycle; freezes evaluation on poll failure; computes `in_scope_keys` | 3 |
| `alerts/rule_spec.py` | per-rule lifecycle (state vs event kind, `for`/resolve-after durations) from `RuntimeConfig` | 4 |
| `alerts/state_machine.py` | `reconcile()`: pending→firing→resolved, silent out-of-scope resolution, per-queue `for` override | 4 |
| `alerts/dispatcher.py` | bounded buffer, batch-window flusher (live cfg), retry+persist per channel | 4 |
| `alerts/message_formatter.py` | batch → Telegram text, HTML-escaped, 4096-char split, VN wording matching the mockup | 4 |
| `alerts/rate_limiter.py` | async token bucket (Telegram ~20/min) | 4 |
| `alerts/channels/telegram_channel.py` | Bot API `sendMessage`, 429/retry_after handling, `target_override` for test-send | 4 |
| `alerts/channels/smtp_channel.py` | aiosmtplib, STARTTLS, plaintext + HTML-alt body, multi-recipient, 15s timeout | 6 |
| `alerts/test_sender.py` | immediate test-send bypassing the batch buffer, 30s per-channel cooldown | 4 |
| `web/auth.py` | router-level HTTP Basic auth (`compare_digest`), `/healthz` stays open | 5 |
| `web/routes_pages.py` | 6 server-rendered pages (Jinja2, request-first `TemplateResponse` — Starlette 1.6 signature) | 5 |
| `web/routes_api.py` | JSON API backing the pages; every list endpoint clamps limit/days server-side | 5 |
| `web/routes_config.py` | Config screen API: GET/PUT config, override CRUD, preview-matches, test-connection, test-message | 5 |
| `web/config_schemas.py` | `secrets_status` = `{configured, hint}` only — `RuntimeConfig` structurally excludes secrets | 5 |
| `db/repositories/report_repo.py` | daily/weekly/top-queues/firing-minutes SQL, `AT TIME ZONE` local-day bucketing | 5 |
| `main.py` | app factory, lifespan wiring (pool → migrations → config → rule engine → alerting → web → tasks), `/healthz` | 1–5 |

## Dashboard (phase 5)

- Server-rendered Jinja2 pages + vanilla JS (no framework, no CDN — `app.js`/`config.js` vendored)
- `queue_state` gained `publish_rate`/`deliver_rate`/`ack_rate` columns (migration 005) — the
  Queues page reads `queue_state` (O(queues)), not `queue_snapshots` (O(history)), so rates
  needed to live on the compact table too
- Config screen: merge-patch save (`PUT /api/config {data, version}`), optimistic concurrency
  (409 on stale version), live matched-queues preview reusing the poller's own `queue_filter.select()`
- **Known Starlette 1.6 gotcha**: `Jinja2Templates.TemplateResponse` takes `request` as the
  first positional arg now (`(request, name, context)`), not the older `(name, context)` —
  the old signature silently misassigns args (context becomes an unhashable "name") and raises
  deep inside Jinja's template cache. Caught by `test_web_auth.py`, not by ruff/mypy.
- EXPLAIN verified `dlq_events` filtered-by-queue queries use the composite index; `alerts`
  ORDER BY first_seen correctly seq-scans at the current tiny row count (expected planner
  behavior, not a bug) — a real 1M-row load benchmark was not performed (no test-data generator
  built for this); revisit if a report page is ever observed to be slow in practice.

## Data flow (implemented)

Every `poll_interval_seconds` (runtime config, hot-reloadable): reload `EffectiveConfig` →
fetch `/api/queues` per vhost → map + filter → append `queue_snapshots`, upsert `queue_state`,
record `poll_runs` → `PollResult{cfg, samples, previous}` → `RuleEngine.evaluate()`:
- poll failed ⇒ **frozen** (no queue rules evaluated; only `monitor_scrape_failed` after N
  consecutive failures) — prevents phantom "resolved" floods on outage
- poll ok ⇒ per-queue overrides resolved once, then `no_consumer_backlog` / `high_backlog`
  (off by default) / `dlq_growth` evaluated; DLQ arrivals persisted to `dlq_events`
- `EvaluationResult{conditions, dlq_events, frozen, in_scope_keys}` → `state_machine.reconcile()`:
  - `frozen` ⇒ resolution pass skipped entirely (no phantom "resolved" during an outage)
  - condition present ⇒ new alert (`pending` for state rules, `firing` immediately for event
    rules) or advance existing (`pending→firing` after `for` elapses, `firing` repeats after
    `alert_repeat_interval_minutes`, event alerts accumulate `event_total`)
  - condition absent: `pending` ⇒ deleted silently; `firing` with key outside `in_scope_keys`
    (pattern/override change, queue gone) ⇒ resolved **silently**; otherwise resolved normally
    after a grace period, with a notification unless `alert_send_resolved=false`
  - `Notification`s → `NotificationDispatcher`: buffered, flushed on batch-window/count,
    formatted (`message_formatter`, matches the mockup's Telegram preview), rate-limited,
    sent with retry — failure never advances `last_notified_at` (natural retry next cycle)

Dev note: host may run a native Postgres on 5432 — dev compose maps container Postgres to
`127.0.0.1:15432` (also dodges Windows/Hyper-V excluded port ranges 55xxx).

## Key decisions

- **Lifespan pattern**: DB pool + background poll task attach to FastAPI lifespan (phase 2)
- **Fail fast**: invalid/missing config aborts startup with a named-field error
- **Two-tier config**: secrets = env only (masked everywhere); non-secret runtime config = DB-backed, editable via dashboard, env values seed first boot
- **DLQ detection**: cumulative `message_stats.publish` counter, not depth delta (see plan phase 03)
- **Poll failure freezes rule evaluation** to avoid false RESOLVED floods (plan phase 03/04)

## Deployment (phase 6)

**Docker:** multi-stage build (stage 1: build venv with compiler; stage 2: slim runtime, non-root `app` user). Image: ~200MB.

**Stack:** `docker-compose.yml` defines bio-queue-monitor service + optional postgres:16-alpine. Single replica enforced (`deploy.replicas: 1`) via advisory lock (see `poller/poll_service.py`). Service sits behind a reverse proxy (nginx/caddy) terminating TLS — dashboard never exposed plain HTTP.

**Postgres:** either local container (named volume `pgdata:/var/lib/postgresql/data`) or external managed instance (point `DATABASE_URL` at it, remove postgres service + depends_on).

**Healthcheck:** `GET /healthz` (requires DB connection, 200 OK = healthy). Interval 30s, timeout 5s, start-period 20s.

**Logging:** json-file driver, max-size 10m, max-file 3 (rotate after 3 × 10MB = 30MB).

**Migrations:** run automatically at container start (idempotent, forward-only schema). Config row (`app_config`) preserved across redeploys.

## Failure modes

| Failure | Impact | Recovery |
|---------|--------|----------|
| Poll fails (RabbitMQ unreachable) | Evaluation frozen, no alerts evaluated, existing alerts not auto-resolved | Poll retries next cycle; after 3 consecutive failures, `monitor_scrape_failed` alert fires |
| Postgres down at startup | Container exits (fail fast); advisory lock never acquired | Fix DB connectivity, restart container; migrations re-apply (idempotent) |
| Postgres volume lost | Alert/event history wiped | Restore from backup; service self-heals baseline on next poll (no false re-alerts) |
| Config row corrupted | JSON parse error; falls back to env defaults (degrade not crash) | `DELETE FROM app_config; -- restart` resets to env |
| Telegram send fails | Retry 1s/3s/9s; if all fail, `alert_notifications` records status=failed, `last_notified_at` NOT touched | Dispatcher naturally retries next cycle (repeat interval unchanged) |
| SMTP send fails | Same retry + record behavior as Telegram | One channel failing doesn't block the other; each gets separate `alert_notifications` row |
| Config change mid-flush | Settings read fresh each flush cycle (no race, no restart needed) | Change applies to current flush |
| Second instance started | Advisory lock prevents double-poll; idle instance logs warning and sits idle | Kill idle instance; single-instance is enforced |

## Dev environment

`docker-compose.dev.yml`: postgres:16-alpine (5432) + rabbitmq:3.13-management-alpine (5672/15672). App runs on host via uvicorn.

# System Architecture

**Updated:** 2026-08-14 · Phase 3 (rule engine + DLQ events live; alerting/dashboard land in phases 4–5)

```
                        ┌──────────────────────────────────────────────┐
                        │  bio-queue-monitor (FastAPI, single service) │
┌────────────────┐      │                                              │
│ RabbitMQ cloud │◄─────┤  poller (30–60s) ── Management HTTP API      │
│ /api/queues    │      │     │                                        │
│ (mgmt API)     │      │     ▼                                        │
└────────────────┘      │  rule engine ─► alert engine ─► Telegram/SMTP│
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
| `rules/engine.py` | orchestrates enabled rules per cycle; freezes evaluation on poll failure | 3 |
| `main.py` | app factory, lifespan wiring (pool → migrations → config → rule engine → tasks), `/healthz` | 1–3 |

## Data flow (implemented)

Every `poll_interval_seconds` (runtime config, hot-reloadable): reload `EffectiveConfig` →
fetch `/api/queues` per vhost → map + filter → append `queue_snapshots`, upsert `queue_state`,
record `poll_runs` → `PollResult{cfg, samples, previous}` → `RuleEngine.evaluate()`:
- poll failed ⇒ **frozen** (no queue rules evaluated; only `monitor_scrape_failed` after N
  consecutive failures) — prevents phantom "resolved" floods on outage
- poll ok ⇒ per-queue overrides resolved once, then `no_consumer_backlog` / `high_backlog`
  (off by default) / `dlq_growth` evaluated; DLQ arrivals persisted to `dlq_events`
- `EvaluationResult{conditions, dlq_events, frozen}` awaits the phase-4 alert state machine

Dev note: host may run a native Postgres on 5432 — dev compose maps container Postgres to
`127.0.0.1:15432` (also dodges Windows/Hyper-V excluded port ranges 55xxx).

## Key decisions

- **Lifespan pattern**: DB pool + background poll task attach to FastAPI lifespan (phase 2)
- **Fail fast**: invalid/missing config aborts startup with a named-field error
- **Two-tier config**: secrets = env only (masked everywhere); non-secret runtime config = DB-backed, editable via dashboard, env values seed first boot
- **DLQ detection**: cumulative `message_stats.publish` counter, not depth delta (see plan phase 03)
- **Poll failure freezes rule evaluation** to avoid false RESOLVED floods (plan phase 03/04)

## Dev environment

`docker-compose.dev.yml`: postgres:16-alpine (5432) + rabbitmq:3.13-management-alpine (5672/15672). App runs on host via uvicorn.

---
title: "Bio Queue Monitor — Cloud RabbitMQ Monitoring Service"
description: "Self-coded Python service polling Cloud RabbitMQ Management API for stuck-queue + DLQ detection, with dedup/batched Telegram+email alerting and a simple web dashboard."
status: completed
priority: P1
effort: 38h
branch: main
tags: [feature, backend, infra, monitoring, python, postgres]
created: 2026-08-14
---

# Bio Queue Monitor — Implementation Plan

## Overview

Greenfield Python service. Polls **Cloud RabbitMQ Management HTTP API** only (no port-site agent, no shovel monitoring, no Prometheus/Grafana/Alertmanager). Detects (a) queues with backlog + zero consumers sustained N minutes, (b) new messages entering DLQs. Persists snapshots/events/alerts to Postgres. Alerts to Telegram (phase 4) + SMTP (phase 6) with dedup + state machine + batch window + repeat interval. Serves a server-rendered dashboard (6 screens incl. runtime **Config** editor) with queue table, DLQ timeline, alert history, daily/weekly reports.

**Lifecycle note (2026-08-15):** implementation completed and retained as the behavioral reference. It is superseded for production by [the .NET 10 parity rewrite plan](../260815-0915-dotnet10-parity-rewrite/plan.md). No open dependency remains between the plans.

**Design source of truth:** approved mockup `./visuals/dashboard-mockups.html` (6 screens: Overview, Queues, DLQ Events, Alerts, Reports, Config). UI work must match it; deviations need a note in the phase file.

## Phases

| # | Phase | Status | Effort | Link |
|---|-------|--------|--------|------|
| 1 | Scaffolding, config, dev env | Done | 3h | [phase-01](./phase-01-scaffolding-config-devenv.md) |
| 2 | Mgmt API client, DB schema, poller, config service | Done | 7.5h | [phase-02](./phase-02-management-api-client-and-storage.md) |
| 3 | Rule engine + DLQ events + per-queue overrides | Done | 5h | [phase-03](./phase-03-rule-engine-and-dlq-events.md) |
| 4 | Alert engine + Telegram channel | Done | 7.5h | [phase-04](./phase-04-alert-engine-and-telegram.md) |
| 5 | Dashboard + reports + Config screen | Done | 9h | [phase-05](./phase-05-dashboard-and-reports.md) |
| 6 | SMTP, integration tests, Docker, docs | Code done, deploy pending | 6h | [phase-06](./phase-06-smtp-tests-deployment-docs.md) |

Sequential. Each phase ships working, testable code + its own unit tests. Phase 6 adds integration/e2e + packaging.

## Architecture (one process)

```
┌─ bio-queue-monitor (FastAPI, 1 process, 1 instance) ────────────────────────┐
│ config_service: env defaults ⊕ app_config(DB) ⇒ EffectiveConfig             │
│   reloaded at top of every cycle — UI edits apply with no restart           │
│                                                                             │
│ poll loop (every N s, advisory-locked, single-flight)                       │
│   mgmt_client ─► queue_filter ─► queue_snapshots + queue_state              │
│     ▼                                                                       │
│   rule_engine (+ per-queue overrides) ─► dlq_events, conditions             │
│     ▼                                                                       │
│   alert_state_machine (pending→firing→resolved, dedup key)                  │
│     ▼                                                                       │
│   dispatcher (batch window, repeat interval, rate limit) ──► Telegram / SMTP │
│     └─► alert_notifications                                                 │
│                                                                             │
│ web: Jinja2 pages + /api/* JSON + Config screen  ◄── Postgres               │
└─────────────────────────────────────────────────────────────────────────────┘
     ▲ Cloud RabbitMQ Mgmt API :15672 (basic auth, read-only monitoring user)
```

## Key Decisions

- **Single process, single instance.** Poller + rules + alerting + web in one FastAPI app. Postgres advisory lock guards the poll loop so a second instance cannot double-alert. No HA, no multi-tenant (YAGNI).
- **Two-tier config (approved scope addition).** SECRETS (rabbitmq/smtp/dashboard passwords, telegram bot token) stay **env-only**, shown masked + read-only, never written to Postgres. Non-secret runtime config (vhosts, poll interval, glob patterns, rule toggles+thresholds, batch window, repeat interval, send-resolved, telegram chat id, smtp host/recipients) lives in Postgres, editable from the Config screen. **Env = seed defaults on first boot; DB wins thereafter.** Applies next poll cycle, no restart.
- **Config = single JSONB row**, not key/value: read whole each cycle, saved whole by the form's save bar, `version` column gives optimistic concurrency in ~5 LOC.
- **Per-queue rule overrides** in their own table, glob-matched, with deterministic precedence and an "disable alerts entirely" mode.
- **Python files = snake_case** (importable modules; global RULES.md); kebab-case for `.md`/`.sql`/`.yml`/`.html`; files <200 LOC.
- **asyncio task loop, not APScheduler**; **asyncpg + plain SQL + numbered migrations**, no ORM (7 flat tables).
- **DLQ detection prefers `message_stats.publish` cumulative counter** over depth delta (depth delta misses events when someone drains the DLQ). Depth delta = documented fallback. Counter reset handled.
- **Dashboard: Jinja2 + vanilla JS fetch.** No npm, no build step. HTTP Basic auth on by default — mandatory now that the dashboard can write config.
- **Stale-data safety:** if a poll fails, evaluation is frozen — alerts are never auto-resolved from missing data. Consecutive failures raise a `monitor_scrape_failed` alert.

## Dependencies

- Python 3.12+: `fastapi`, `uvicorn`, `httpx`, `asyncpg`, `pydantic-settings`, `jinja2`, `aiosmtplib` (ph6); dev: `pytest`, `pytest-asyncio`, `ruff`.
- Postgres 15+; Cloud RabbitMQ with `rabbitmq_management` + read-only `monitoring` user.
- Telegram bot token + chat id (ph4); SMTP relay (ph6); Docker + compose on the deploy host.

## Unresolved Questions

1. ~~Vhost/DLQ naming~~ — now runtime-editable with a live matched-queues preview, so bad defaults self-correct. Still worth a `GET /api/queues` dump to seed env defaults.
2. Queue count (affects page_size / poll interval). Assumed <500.
3. RabbitMQ user with `monitoring` tag available, or must reuse admin? (prefer least-privilege)
4. Mgmt API TLS cert valid or self-signed (needs `RABBITMQ_VERIFY_TLS=false`)?
5. Postgres: shared instance or new container in the compose stack? Affects backup ownership.
6. Egress to api.telegram.org allowed from the cloud host? If blocked, SMTP moves into phase 4.
7. Alert recipients: one group chat for all severities, or split ops/manager?
8. Retention 30d snapshots / 180d events — confirm against disk budget.
9. Single shared dashboard login ⇒ audit records "admin", not a person. Acceptable, or per-user logins needed?
10. Mockup's optional **high-backlog** rule (ready > X for Y min, default OFF) wasn't in the original requirements — kept as cheap reuse of state-alert machinery. Confirm wanted, else drop.
11. Auto-discovery OFF = "watch only the listed queues, exact names, no globbing" — confirm reading matches intent.

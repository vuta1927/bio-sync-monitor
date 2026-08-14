# System Architecture

**Updated:** 2026-08-14 · Phase 1 (skeleton in place; poller/rules/alerting land in phases 2–4)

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
| `config.py` | `Settings` (env/.env, validated, cached) — single config source; secrets env-only | 1 |
| `logging_setup.py` | UTC structured logging + secret redaction | 1 |
| `main.py` | app factory, lifespan (attach point for DB pool + poll task), `/healthz` | 1 |

## Key decisions

- **Lifespan pattern**: DB pool + background poll task attach to FastAPI lifespan (phase 2)
- **Fail fast**: invalid/missing config aborts startup with a named-field error
- **Two-tier config**: secrets = env only (masked everywhere); non-secret runtime config = DB-backed, editable via dashboard, env values seed first boot
- **DLQ detection**: cumulative `message_stats.publish` counter, not depth delta (see plan phase 03)
- **Poll failure freezes rule evaluation** to avoid false RESOLVED floods (plan phase 03/04)

## Dev environment

`docker-compose.dev.yml`: postgres:16-alpine (5432) + rabbitmq:3.13-management-alpine (5672/15672). App runs on host via uvicorn.

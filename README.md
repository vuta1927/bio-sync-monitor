# bio-queue-monitor

Self-hosted monitor for RabbitMQ (Cloud ETC): watches queues + DLQs via the Management HTTP API, records DLQ events, alerts through Telegram/email with dedup + batching, serves a dashboard with reports.

**Scope:** monitors ONE RabbitMQ cluster (cloud side) by polling its Management API. No third-party monitoring stack (Prometheus/Grafana/etc.).

## Quickstart (dev)

```bash
# 1. infra: Postgres 16 + RabbitMQ 3.13 (management UI at localhost:15672, guest/guest)
docker compose -f docker-compose.dev.yml up -d

# 2. app
python -m venv .venv
.venv/Scripts/pip install -e .[dev]        # Windows (Linux/macOS: .venv/bin/pip)
cp .env.example .env
.venv/Scripts/uvicorn app.main:app --port 8080

# 3. verify
curl http://localhost:8080/healthz
```

## Configuration

All config via env vars (`.env` supported in dev). See [.env.example](.env.example) — it documents every variable. Required: `DATABASE_URL`, `RABBITMQ_MGMT_URL`, `RABBITMQ_PASSWORD` (+ `DASHBOARD_PASSWORD` when dashboard auth is on).

Secrets (passwords, tokens) are env-only and masked in logs/UI. Non-secret runtime config (patterns, thresholds, channels) will be editable from the dashboard Config screen (DB-backed, env values act as first-boot defaults).

## Development

```bash
.venv/Scripts/ruff check .
.venv/Scripts/pytest
```

Docs live in [docs/](docs/). Implementation plan: `plans/260814-1051-rabbitmq-cloud-queue-monitor/`.

## Status

Phase 1 (scaffolding/config/dev-env) — done. Next: poller + storage (phase 2).

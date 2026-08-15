# bio-queue-monitor

Self-hosted monitor for RabbitMQ (Cloud ETC): watches queues + DLQs via the Management HTTP API, records DLQ events, alerts through Telegram/email with dedup + batching, serves a dashboard with reports.

**Scope:** monitors ONE RabbitMQ cluster (cloud side) by polling its Management API. No third-party monitoring stack (Prometheus/Grafana/etc.).

## Architecture

```
                        ┌──────────────────────────────────────────────┐
                        │  bio-queue-monitor (.NET 10/ASP.NET Core,    │
┌────────────────┐      │  single instance)                           │
│ RabbitMQ cloud │◄─────┤  PollWorker (configurable interval)          │
│ /api/queues    │      │     ├─► queue snapshots + state              │
│ (mgmt API)     │      │     │                                        │
└────────────────┘      │     ▼                                        │
                        │  rule engine + DLQ detection                 │
                        │     ├─► conditions (stuck queues, DLQs, ...)│
                        │     │                                        │
                        │     ▼                                        │
                        │  alert state machine + dispatcher            │
                        │     ├─► Telegram + SMTP (batch, dedup, repeat)
                        │     │                                        │
                        │  dashboard (Razor Pages, Config screen, reports) │
                        │     ▲                                        │
                        └────┼──────────────────────────────────────────┘
                             │
                        PostgreSQL (snapshots, events, alerts,
                             runtime config, audit) via Npgsql + Dapper
```

**Design:** single process, single instance per RabbitMQ cluster. Advisory lock prevents double-polling. Reverse proxy (nginx/caddy) terminates TLS; dashboard never exposed plain HTTP.

**Stack:** .NET 10 / ASP.NET Core (Minimal API + Razor Pages), Dapper + Npgsql, MailKit for SMTP, `BackgroundService` workers for polling/dispatch/retention. Originally built in Python/FastAPI; rewritten for parity — see `docs/development-roadmap.md`.

## Quickstart (dev)

```bash
# 1. infra: Postgres 16 + RabbitMQ 3.13 (management UI at localhost:15672, guest/guest)
docker compose -f docker-compose.dev.yml up -d

# 2. app (requires .NET 10 SDK — see global.json for the exact pinned version)
cp .env.example .env
dotnet run --project src/BioQueueMonitor

# 3. verify
curl http://localhost:8080/healthz
```

## Configuration

**Two-tier config model:**

| Setting | Type | Where | Notes |
|---------|------|-------|-------|
| **Env-only (secrets + bootstrap)** | | | Shown masked in dashboard; falls back on DB errors |
| `DATABASE_URL` | SecretStr | `.env` | Postgres DSN, required |
| `RABBITMQ_MGMT_URL` | URL | `.env` | Management API endpoint (e.g., `http://localhost:15672`) |
| `RABBITMQ_USER` | string | `.env` | Monitoring user (read-only, tag `monitoring`) |
| `RABBITMQ_PASSWORD` | SecretStr | `.env` | Monitoring user password, required |
| `RABBITMQ_VERIFY_TLS` | bool | `.env` | False for self-signed certs; risky — see deployment guide |
| `POLL_TIMEOUT_SECONDS` | int (1–30) | `.env` | Per-request timeout; must be < `poll_interval_seconds` |
| `TELEGRAM_BOT_TOKEN` | SecretStr | `.env` | Telegram Bot API token; required if Telegram enabled |
| `TELEGRAM_MAX_MSG_PER_MIN` | int | `.env` | Rate limiter; stay under Telegram's ~20/min limit |
| `SMTP_USER` | string | `.env` | SMTP auth username (can be empty for relay-no-auth) |
| `SMTP_PASSWORD` | SecretStr | `.env` | SMTP auth password; required if SMTP enabled |
| `SMTP_STARTTLS` | bool | `.env` | Use STARTTLS; false = unencrypted (not recommended) |
| `DASHBOARD_PASSWORD` | SecretStr | `.env` | HTTP Basic auth password; required if auth enabled |
| `LOG_LEVEL` | string | `.env` | `INFO` (default), `DEBUG` for verbose output |
| **Editable in UI (Config screen, DB-backed)** | | | Apply next poll cycle; no restart needed |
| `poll_interval_seconds` | int ≥10 | DB | Polling frequency (default 30s) |
| `vhosts` | CSV | DB | Empty = all vhosts; comma-separated list otherwise |
| `queue_include_patterns` | glob list | DB | Include queues matching patterns (default `*`) |
| `queue_exclude_patterns` | glob list | DB | Exclude queues matching patterns (default `amq.*`) |
| `auto_discover` | bool | DB | If false, include/exclude patterns are exact names |
| `dlq_patterns` | glob list | DB | Patterns matching DLQs (default `*.dlq,*-dlq,*.dead-letter`) |
| `rule_no_consumer_enabled` | bool | DB | Alert if queue has messages but no consumers for N min |
| `rule_no_consumer_for_minutes` | int ≥1 | DB | Time threshold (default 10 min) |
| `rule_no_consumer_min_ready` | int ≥1 | DB | Min messages to trigger (default 1) |
| `rule_dlq_enabled` | bool | DB | Alert on new DLQ arrivals |
| `rule_scrape_fail_enabled` | bool | DB | Alert if poll fails N consecutive times |
| `rule_scrape_fail_after` | int ≥1 | DB | Consecutive failures before alerting (default 3) |
| `rule_high_backlog_enabled` | bool | DB | Optional: alert if ready > threshold for N min (default OFF) |
| `rule_high_backlog_threshold` | int ≥1 | DB | Message count threshold (default 5000) |
| `rule_high_backlog_for_minutes` | int ≥1 | DB | Time threshold (default 10 min) |
| `alert_batch_window_seconds` | int ≥1 | DB | Batch multiple alerts if arriving within N sec (default 60s) |
| `alert_repeat_interval_minutes` | int ≥1 | DB | Re-send firing alerts every N min (default 240 min = 4h) |
| `alert_send_resolved` | bool | DB | Send notification when alert resolves (default true) |
| `telegram_enabled` | bool | DB | Enable/disable Telegram channel |
| `telegram_chat_id` | string | DB | Telegram chat ID; required if channel enabled |
| `smtp_enabled` | bool | DB | Enable/disable SMTP channel |
| `smtp_host` | string | DB | SMTP relay hostname; required if channel enabled |
| `smtp_port` | int | DB | SMTP port (default 587) |
| `smtp_from` | email | DB | Sender address; required if channel enabled |
| `smtp_recipients` | CSV | DB | Recipient email(s); required if channel enabled |

**Config precedence:** at boot, env values seed `app_config` table (if no row exists). Later, DB wins. Editing `.env` after first boot has no effect — delete the row to reset: `DELETE FROM app_config; --` restart.

## Alert semantics

**Batch window:** notifications arriving within `alert_batch_window_seconds` are merged into one message per channel.

**Repeat interval:** once firing, alerts send again every `alert_repeat_interval_minutes` until resolved.

**Deduplication:** one durable alert per `(rule, vhost?, queue?)` tuple (dedup_key). State lifecycle: `pending` (rule condition new) → `firing` (after `for_minutes` elapses for state rules, immediately for events) → `resolved` (condition gone or queue removed/pattern changed). Resolved alerts send a final notification (unless `alert_send_resolved=false`) and expire from the database after `dlq_resolve_after_minutes`.

**Per-channel dispatch:** Telegram and SMTP receive the same batch. Sent concurrently — one channel's failure never blocks the other. Each channel gets its own `alert_notifications` row (sent/failed status). `last_notified_at` advances **if ≥1 channel succeeds**, resetting the repeat timer across both channels.

**Per-queue overrides:** rule params (e.g., `for_minutes`) can be lowered per queue via glob-matched override rules.

## Development

```bash
dotnet format BioQueueMonitor.slnx --verify-no-changes
dotnet build BioQueueMonitor.slnx -c Release
dotnet test --project tests/BioQueueMonitor.UnitTests/BioQueueMonitor.UnitTests.csproj -c Release
dotnet test --project tests/BioQueueMonitor.IntegrationTests/BioQueueMonitor.IntegrationTests.csproj -c Release
```

Docs live in [docs/](docs/). .NET 10 parity rewrite plan: `plans/260815-0915-dotnet10-parity-rewrite/`. Original Python implementation plan (superseded): `plans/260814-1051-rabbitmq-cloud-queue-monitor/`.

## Troubleshooting

**`401 Unauthorized` from RabbitMQ Management API:**
- Verify `RABBITMQ_USER` and `RABBITMQ_PASSWORD` are correct for your monitoring user (see deployment guide).
- Confirm the user has the `monitoring` tag (read-only) and read perms on target vhosts: `rabbitmqctl set_permissions -p / monitoring "^$" "^$" ".*"`

**No Telegram messages arrive:**
- Dashboard Config → Telegram card: check "enabled", "send test" to verify connectivity. If test fails, check `TELEGRAM_BOT_TOKEN` and `TELEGRAM_CHAT_ID`.
- Logs show `channel telegram raised unexpectedly` — likely token/chat ID mismatch or API rate-limit (Telegram ~20/min).

**No SMTP emails arrive:**
- Dashboard Config → SMTP card: check "enabled", "send test". If test fails, verify host/port/from/recipients and `SMTP_PASSWORD` env var.
- Check firewall/relay access: egress to SMTP_HOST:SMTP_PORT must be allowed.
- SMTP relay may reject sender address or recipient list — check relay logs.

**`INFO advisory lock acquired` in logs but app stops polling:**
- Two instances detected on same DB. Kill the idle instance (the one not in an active poll). Single-instance constraint is enforced by advisory lock to prevent double-alerting.

**Edited `.env` but settings didn't change:**
- Config table wins over env vars after first boot. To reset: `DELETE FROM app_config; -- restart container`. Env values re-seed on next startup.

**Alert not firing even though queue condition is true:**
- Check Dashboard Config screen → relevant rule (e.g., "No Consumer") — verify enabled and thresholds.
- Check Alerts page for a `pending` alert; state rules wait `for_minutes` before entering `firing`.
- Check queue override rules; an override may disable this rule for that queue.

## Status

Rewritten from Python/FastAPI to .NET 10/ASP.NET Core for parity (schema, API, dashboard, alert semantics, and operational topology all preserved). Rewrite phases 1–6 complete (contracts, DB/config, poller/rules, alerts, API/dashboard, parity gate — 229/229 Python scenarios mapped); phase 7 (CI/Docker/docs cutover) in progress. Service ready for production deployment on the .NET runtime.

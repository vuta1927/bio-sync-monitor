# Deployment Guide

**Updated:** 2026-08-15 · .NET 10 parity rewrite (Phase 7 cutover)

## Prerequisites

**Host:** Linux (Rocky/CentOS/Ubuntu/Debian) with Docker + Docker Compose. Fresh clones only need .NET 10 SDK (see `global.json` for the exact pinned version) + Docker — no Python toolchain required.

**Postgres:** PostgreSQL 15+ (local container, external managed instance, or RDS/Azure Database). Connection string in `DATABASE_URL` env var (e.g., `postgresql://user:pass@host:5432/bioqueue`).

**RabbitMQ:** Cloud RabbitMQ with `rabbitmq_management` plugin enabled (standard on cloud providers). Monitoring user must exist with read-only tag (see below).

**Network:** Egress from deploy host to:
- RabbitMQ Management API (`RABBITMQ_MGMT_URL`, typically `:15672`)
- Telegram API (`api.telegram.org:443`) if Telegram enabled
- SMTP relay (`SMTP_HOST:SMTP_PORT`) if SMTP enabled
- Postgres (`DATABASE_URL` host/port)

**TLS:** Reverse proxy (nginx, caddy, or HAProxy) must terminate TLS on the dashboard. Service listens on `8080` internally; never expose directly on HTTP.

## Build & run

**Local dev (app on host, infra in Docker):**
```bash
docker compose -f docker-compose.dev.yml up -d   # Postgres 16 + RabbitMQ 3.13 (mgmt UI :15672)
cp .env.example .env
dotnet run --project src/BioQueueMonitor
curl http://localhost:8080/healthz
```

**Run tests:**
```bash
dotnet test --project tests/BioQueueMonitor.UnitTests/BioQueueMonitor.UnitTests.csproj -c Release
dotnet test --project tests/BioQueueMonitor.IntegrationTests/BioQueueMonitor.IntegrationTests.csproj -c Release
```

**Container image:**
```bash
docker build -t bio-queue-monitor:latest .   # multi-stage: sdk:10.0.203 -> aspnet:10.0, non-root
docker compose up -d                          # full production stack (app + postgres)
```

## RabbitMQ monitoring user setup

Create a read-only user for monitoring (least privilege; avoid reusing admin credentials):

```bash
# SSH to RabbitMQ node, or run via docker/kubectl
rabbitmqctl add_user monitoring <password>
rabbitmqctl set_user_tags monitoring monitoring
rabbitmqctl set_permissions -p / monitoring "^$" "^$" ".*"
```

**Explanation:**
- `rabbitmqctl add_user monitoring <password>` — creates the user
- `set_user_tags monitoring monitoring` — assigns the built-in `monitoring` tag (read-only, cannot write/configure)
- `set_permissions -p / monitoring "^$" "^$" ".*"` — grants permission to read (last `.*`) but not configure or write (first two are empty regex `^$` = no match):
  - `configure=^$` — cannot declare/delete exchanges/queues
  - `write=^$` — cannot publish or set properties
  - `read=.*` — can read any resource (needed to fetch queue stats via Management API)

Test the user: `curl -u monitoring:password http://rabbitmq-host:15672/api/queues`.

## TLS & reverse proxy

**Never expose the dashboard on plain HTTP publicly.** At minimum:

**nginx example:**
```nginx
upstream bio-queue-monitor {
  server 127.0.0.1:8080;
}

server {
  listen 443 ssl http2;
  server_name queue-monitor.example.com;
  
  ssl_certificate /path/to/cert.pem;
  ssl_certificate_key /path/to/key.pem;
  ssl_protocols TLSv1.2 TLSv1.3;
  
  location / {
    proxy_pass http://bio-queue-monitor;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto https;
  }
}

server {
  listen 80;
  server_name queue-monitor.example.com;
  return 301 https://$server_name$request_uri;
}
```

**TLS verification:** Set `RABBITMQ_VERIFY_TLS=true` (default) for production. If RabbitMQ uses a self-signed cert (dev/test only): `RABBITMQ_VERIFY_TLS=false` — flag this in your deployment security review; self-signed leaves you open to MITM in untrusted networks.

## Backup strategy

Postgres contains two categories of data:

| Table | Category | Retention | Backup importance |
|-------|----------|-----------|-------------------|
| `queue_snapshots` | History | 30 days (configurable `SNAPSHOT_RETENTION_DAYS`) | Nice-to-have; service re-establishes from live polling |
| `queue_state` | Current baseline | Live | Auto-discarded on poll failure; rebuilds on recovery |
| `alerts`, `dlq_events` | Audit/history | 180 days events, alerts indefinite | Important; audit trail for incidents |
| `app_config` | Runtime config | **Preserved on redeploy** | **Critical**; losing it = reset to env defaults |
| `queue_rule_overrides` | Rule tuning | **Preserved on redeploy** | **Important**; losing it = lose custom per-queue tuning |

**Backup command (local container or managed instance):**

```bash
# Nightly backup (add to crontab, e.g., 02:00 UTC)
/usr/bin/pg_dump -h <host> -U <user> -d bioqueue > /backup/bioqueue-$(date +%Y%m%d).sql.gz
# or
docker exec bio-queue-monitor-postgres-1 pg_dump -U bioqueue bioqueue | gzip > /backup/bioqueue-$(date +%Y%m%d).sql.gz
```

**Retention:** keep ≥3 rolling days (covers a fast-recovery RTO). `app_config` + `queue_rule_overrides` now fit in every backup, so the classification doesn't need to separate config backups.

## Deployment checklist

### 1. Environment setup

- [ ] Create `.env` file from `.env.example` (never commit real secrets).
- [ ] Set required secrets: `DATABASE_URL`, `RABBITMQ_PASSWORD`, `DASHBOARD_PASSWORD`, `TELEGRAM_BOT_TOKEN` (if using Telegram).
- [ ] If SMTP enabled: set `SMTP_HOST`, `SMTP_FROM`, `SMTP_TO`, `SMTP_PASSWORD` (username optional if relay allows).
- [ ] Set `RABBITMQ_MGMT_URL` (e.g., `https://rabbitmq.company.com:15671` for Cloud RabbitMQ).
- [ ] Verify egress: test connectivity to all external hosts (RabbitMQ, Telegram API, SMTP relay).

### 2. Pre-deployment tests

On your local dev machine before deploying:

```bash
# Verify config validation and build are clean
dotnet build BioQueueMonitor.slnx -c Release
dotnet test --project tests/BioQueueMonitor.UnitTests/BioQueueMonitor.UnitTests.csproj -c Release --no-build

# Test RabbitMQ connectivity
curl -u monitoring:${RABBITMQ_PASSWORD} ${RABBITMQ_MGMT_URL}/api/queues

# Test Postgres (if external managed instance)
psql "${DATABASE_URL}" -c "SELECT version();"

# Test SMTP (if enabled): use the Config screen's "Gửi tin thử" button after
# first boot — it exercises the real SmtpChannel (MailKit, host/port/starttls/
# auth) end to end.
```

### 3. First deployment

```bash
# On deploy host, in the repo directory:
docker compose build
docker compose up -d

# Wait for migrations (watch logs)
docker compose logs -f bio-queue-monitor

# Verify health
curl http://localhost:8080/healthz
# Expected: 200 OK (DB connected, poll not yet started if startup grace period applies)

# Verify dashboard access (via reverse proxy)
curl -u admin:${DASHBOARD_PASSWORD} https://queue-monitor.example.com/
```

### 4. Pre-production validation checklist

**Real Telegram send (if enabled):**
- [ ] Dashboard Config → Telegram card → verify enabled/chat ID → "send test"
- [ ] Confirm test message arrived in Telegram chat
- [ ] Observe `alert_notifications` row in DB with `status=sent`

**Real SMTP send (if enabled):**
- [ ] Dashboard Config → SMTP card → verify enabled/host/from/recipients → "send test"
- [ ] Confirm test email arrived in inbox
- [ ] Observe `alert_notifications` row with `status=sent`

**Dashboard HTTPS smoke test:**
- [ ] Access dashboard via reverse proxy HTTPS (not via internal 8080)
- [ ] Verify browser shows padlock / valid cert
- [ ] Log in with `DASHBOARD_PASSWORD`

**Config screen live edit:**
- [ ] Change a rule threshold (e.g., lower `rule_no_consumer_for_minutes` from 10 to 5)
- [ ] Save via Config screen "Save" button
- [ ] Observe the next poll cycle picks up the new value (no restart needed)
- [ ] Verify `app_config` row `version` incremented in DB

**Alert firing verification (optional, if test queues available):**
- [ ] Publish a message to a test queue with no consumer
- [ ] Wait `rule_no_consumer_for_minutes` + batch window
- [ ] Verify Telegram/SMTP both receive the alert in parallel
- [ ] Check `alert_notifications` has one row per channel

### 5. 24-hour observation window

After deployment, monitor for:

- [ ] No duplicate alerts on container restart (verify advisory lock is working)
- [ ] No phantom "resolved" alerts during polling success (state machine frozen on failure working)
- [ ] SMTP relay not rate-limiting or quarantining alerts
- [ ] Postgres volume/backup plan operational
- [ ] CPU/memory steady (service should be <100MB resident at 500 queues)

**If issues occur:** Check logs (`docker compose logs bio-queue-monitor`), verify config via Dashboard, check `alert_notifications` and `alerts` tables for audit trail.

### 6. Production cutover

- [ ] All checks above passed
- [ ] Team signed off on 24h observation findings
- [ ] Tag and release: `git tag v0.1.0 && git push origin v0.1.0`
- [ ] Update runbook / on-call docs with dashboard URL, contact info for Telegram chat admins, SMTP relay support contact
- [ ] **Note:** this step (cutover signoff + tag) is an ops action; you will perform it after collecting 24h of evidence

## Upgrade procedure

To deploy a new image version while keeping alert history + config:

```bash
# 1. Pull new image (build or registry pull)
docker pull bio-queue-monitor:v0.2.0  # or docker compose build

# 2. Update docker-compose.yml to reference new tag (if using registry)
# or just rebuild: docker compose build --pull

# 3. Restart service (migrations run automatically at startup)
docker compose down bio-queue-monitor
docker compose up -d

# 4. Verify migrations applied
docker compose logs bio-queue-monitor | grep "migration"

# 5. Verify health
curl http://localhost:8080/healthz
```

**Guarantees:** config row (`app_config`) and override rules (`queue_rule_overrides`) are preserved. Schema is **additive-only** (never destructive), so an older image can read a newer schema (safe downgrade). New image tolerates missing keys from an old config row (falls back to env defaults).

## Rollback procedure

If a new image has a critical bug:

```bash
# 1. Rollback to previous image tag
docker compose.yml: change image: bio-queue-monitor:v0.2.0 → bio-queue-monitor:v0.1.0

# 2. Restart
docker compose down
docker compose up -d

# 3. Verify
curl http://localhost:8080/healthz
```

**Guarantees:** schema is additive-only, so an older image reads a newer schema without error (unknown columns ignored at app level). Config row written by v0.2.0 is readable by v0.1.0 (missing keys ⇒ env defaults).

**Per-channel rollback:** disable a channel via Config screen (Telegram/SMTP card toggle) without redeploying — takes effect next flush cycle.

## Troubleshooting

**Container won't start:** Check logs (`docker compose logs bio-queue-monitor`). Common issues:
- `invalid configuration: database_url: field required` — `DATABASE_URL` missing or malformed in `.env`
- `postgresql.operational.OperationalError: could not connect` — Postgres not running or unreachable
- Migration error (rare) — check DB schema version; if corrupted, restore from backup

**Advisory lock warning in logs:** `WARNING advisory lock not acquired, poll skipped`. Another container instance is holding the lock and polling. Single-instance is enforced; kill the duplicate. If a container crashed without releasing the lock, it auto-releases when Postgres connection closes (~30s timeout).

**Config changes not applying:** `DELETE FROM app_config; -- restart` resets to env. If values still don't match .env, verify `DATABASE_URL` is writable and backups are not interfering.

**Alert not reaching Telegram:** Check Dashboard Config, "send test". If test fails: review `TELEGRAM_BOT_TOKEN` and `TELEGRAM_CHAT_ID`. Check logs for `ChannelSendError`. Telegram may be rate-limiting (~20 msgs/min) — see `alert_batch_window_seconds` to tune batching.

**Alert not reaching email:** Similar to Telegram: test via Dashboard Config. If SMTP relay is slow, increase `alert_batch_window_seconds` to give it time to collect multiple alerts before flushing.

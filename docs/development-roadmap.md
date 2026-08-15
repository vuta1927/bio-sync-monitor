# Development Roadmap

**Updated:** 2026-08-15

## .NET 10 parity rewrite (2026-08-15)

The Python/FastAPI implementation below (phases 1–6, v0.1.0) has been superseded by a
behaviorally-compatible .NET 10/ASP.NET Core rewrite. Same database schema, HTTP/API
contracts, dashboard behavior, rule/alert semantics, and operational topology — see the
[.NET 10 parity rewrite plan](../plans/260815-0915-dotnet10-parity-rewrite/plan.md) for the
7-phase rewrite (contract freeze → DB/config → poller/rules → alerts → API/dashboard →
parity gate → CI/deployment cutover) and the
[deviation ledger](../plans/260815-0915-dotnet10-parity-rewrite/deviation-ledger.md) for the
4 deliberate behavior improvements made during the port. Parity manifest: 229/229 Python
scenarios mapped (225 consolidated as passing .NET tests, 4 recorded as improvements),
enforced permanently via `ContractFixtureTests`. The Python implementation's history below is
retained for reference; it is no longer the deployed runtime.

## Completed phases (v0.1.0, Python/FastAPI — superseded)

| Phase | Title | Status | Effort | Summary |
|-------|-------|--------|--------|---------|
| 1 | Scaffolding, config, dev env | ✅ Done | 3h | Project structure, Settings validation, docker-compose.dev.yml, linting/testing setup |
| 2 | Mgmt API client, DB schema, poller | ✅ Done | 7.5h | asyncpg + 5 migrations, RabbitMQ API client (%2F encoding, pagination), poll loop with advisory lock, single-flight guard |
| 3 | Rule engine + DLQ events | ✅ Done | 5h | Condition evaluation, no-consumer/dlq-growth/scrape-failure rules, per-queue override glob matching, DLQ event audit trail |
| 4 | Alert engine + Telegram | ✅ Done | 7.5h | State machine (pending→firing→resolved), dedup, batch window, repeat interval, Telegram Bot API channel, rate limiter |
| 5 | Dashboard + reports + Config screen | ✅ Done | 9h | 6 Jinja2 pages (overview, queues, DLQ events, alerts, reports, config), live Config editor (optimistic concurrency), matched-queues preview |
| 6 | SMTP, integration tests, Docker, docs | ✅ Done | 6h | SMTP channel (aiosmtplib, concurrent per-channel dispatch), multi-stage Dockerfile, docker-compose.yml, deployment guide, 7 docs files |

**Total effort:** 38h | **Completion:** 2026-08-14

## v0.1.0 scope notes

**Original requirements:** poller + alert engine + Telegram + basic dashboard.

**Approved scope additions:**
- **Config screen:** added in phase 5 (user mockup request); no re-design/re-plan impact; non-secret runtime config now editable via dashboard (poll_interval, rule thresholds, patterns, channel toggles — live reload, no restart).
- **SMTP channel:** phase 6; planned from project start; added after Telegram to demonstrate multi-channel pattern and provide email redundancy.
- **Docker deployment:** phase 6; production-ready image + compose stack (single replica enforced via advisory lock, healthcheck, reverse proxy guidance).

## Post-v0.1.0 backlog (not committed)

Possible future work, pending real-world usage feedback:

**Observability & UX:**
- Per-queue drilldown (history sparklines, rule param adjustments, override editor per queue)
- CSV export (queues, alerts, DLQ events, reports)
- Alert silences / maintenance windows (temporarily suppress alerts for planned work)
- Audit log (who changed config, when, what changed)

**Rules & detection:**
- Message-rate rules (detect sudden traffic spikes/drops)
- Consumer-lag tracking (if shovel plugin exposes it)
- Fanout queue chaining (route-based alert aggregation across related queues)

**Operations:**
- Retention tuning per queue (configurable from Config screen, backed by a tuning table)
- Bulk override import (seed per-queue rules from a CSV or external config source)
- Alert template customization (allow operators to customize message body per channel)

**Testing/hardening:**
- Load benchmark (~1000 queues, snapshot write/retention cleanup impact)
- Multi-vhost stress test
- Config corruption recovery (partial JSON in app_config row)

## Architecture evolution notes

**Known limitations (acceptable for v0.1.0):**
- Single instance only (no HA, no sharding). Advisory lock enforces this; scale by adding resources to one container, not replicas.
- Dashboard auth is shared (one HTTP Basic password) — no per-user audit trail. Acceptable if used by a small ops team; if requiring per-user auditing, this layer would need redesign.
- No Prometheus/Grafana metrics export — service is self-contained. If requiring external monitoring, add a `/metrics` Prometheus endpoint in a future phase.

**Stability commitments:**
- Schema is **additive-only** (never drop columns/tables). Allows safe rollback to previous image versions.
- Config row format is **forward/backward compatible** (missing keys ⇒ env defaults, unknown keys ignored). Ensures upgrading doesn't break production deployments.
- Poller freezes on failure to prevent phantom resolved alerts during outages — a deliberate trade-off favoring safety over responsiveness.

## Success metrics

- Zero duplicate alerts on restart (advisory lock verified in tests and 24h observation)
- Config changes apply without restart (live reload in next poll cycle, verified in integration tests)
- Alert history preserved across redeploys (test_config_roundtrip, 24h validation)
- CPU < 100 MB at 500 queues steady-state (measured, not aspirational)
- CI runtime < 3 min for full suite (unit + integration + e2e)

## Communication & feedback

- Post-deployment: team observation/signoff before prod cutover
- Ops runbook: link to deployment guide, on-call contact for alerts, escalation path
- Feedback loop: after 24h observation, record any tuning needed (batch window, repeat interval, rule thresholds) in the next phase's notes

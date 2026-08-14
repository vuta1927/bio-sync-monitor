# Changelog

All notable changes to bio-queue-monitor are documented here. Format: [Keep a Changelog](https://keepachangelog.com/).

## [v0.1.0] — Unreleased (pending manual pre-prod validation)

**Status:** complete, awaiting ops team 24-hour observation and production cutover approval (see `docs/deployment-guide.md` section 4–6).

### Added

**Core monitoring (phases 1–3):**
- Poller: polls Cloud RabbitMQ Management API every N seconds (configurable, default 30s), single-flight via advisory lock (prevents double-polling).
- Queue tracking: snapshots (history, 30d retention), persistent queue state (baseline for DLQ delta detection).
- Rule engine: evaluates per-queue conditions each cycle.
  - **No Consumer rule:** alerts if queue has messages but zero consumers sustained N minutes.
  - **DLQ Growth rule:** detects new messages in DLQ queues via cumulative publish counter (primary) or depth delta (fallback).
  - **Scrape Failure rule:** alerts after N consecutive poll failures (prevents false resolve floods during outages).
  - **High Backlog rule:** optional; off by default; alerts if queue ready > threshold for N minutes.
- Per-queue override rules: glob-matched, allow per-queue tuning of rule params and disable-all toggle (deterministic precedence: exact > longer glob > rule-specific > global).
- DLQ event audit trail: records message-count deltas and arrival times.

**Alert engine (phase 4):**
- State machine: pending → firing (after `for_minutes`) → resolved (with grace period).
- Dedup: one alert per (rule, vhost?, queue?) tuple; state is durable (Postgres).
- Batch window: collect notifications arriving within N seconds, send as one message per channel.
- Repeat interval: re-send firing alerts every N minutes (default 4h) until resolved.
- Telegram channel: Bot API `sendMessage`, HTML-formatted text, rate-limited (~18/min to stay under Telegram's ~20/min group limit).
- Dispatcher: bounded buffer (500 notifications), flushed on age or count, retry with exponential backoff (1s/3s/9s).

**Dashboard (phase 5):**
- Server-rendered Jinja2 (no build step, no npm, no CDN).
- 6 pages: Overview (counts, recent alerts), Queues (live table with rates), DLQ Events (timeline, message counts), Alerts (history, state), Reports (daily/weekly summaries, top queues, firing-minutes).
- HTTP Basic auth (shared password, all-or-nothing dashboard access).
- **Config screen:** live editor for non-secret runtime settings (poll_interval, rule thresholds, patterns, batch window, repeat interval, channel toggles, smtp/telegram specifics). Optimistic concurrency (version column, 409 on stale write). Changes apply next poll cycle, no restart needed.
- Matched-queues preview: shows which queues match include/exclude patterns in real-time (reuses poller's own `queue_filter.select()`).
- Test-send feature: immediate send to Telegram/SMTP bypassing batch buffer, 30s per-channel cooldown.

**Configuration (phases 1–6):**
- Two-tier config: secrets (passwords, tokens) env-only; non-secret runtime config DB-backed (editable via dashboard).
- Env validation: fail-fast startup if required vars missing; sanitized error messages (no secrets leaked to logs).
- DB fallback: if config row missing, env vars seed on first boot; on read errors, degrade to env defaults (never crash mid-poll).
- Forward/backward compatibility: missing keys ⇒ env defaults, unknown keys silently ignored (safe upgrade/downgrade across versions).

### Changed

**Alert dispatch (phase 6):**
- Concurrent per-channel send: Telegram and SMTP receive the same batch, sent concurrently via `asyncio.gather(..., return_exceptions=True)`.
- One `alert_notifications` row per channel: sent/failed status recorded individually, but `last_notified_at` advances **if ≥1 channel succeeds** (natural retry on failure, no per-channel repeat timer).

**Deployment (phase 6):**
- Docker multi-stage build: stage 1 (build venv), stage 2 (slim runtime, non-root user, healthcheck).
- docker-compose.yml: production stack (service + optional postgres), single replica enforced, logging rotation (10m max-size, 3 files).
- Postgres migrations: run automatically at container start (idempotent, forward-only).
- Config preservation: `app_config` + `queue_rule_overrides` tables survive redeploys.

### Fixed

- (no bug fixes in v0.1.0; shipped as greenfield)

### Docs

- README: full quickstart (dev + prod), architecture diagram, config table split (env vs UI), alert semantics, troubleshooting (401 API errors, missing messages, advisory lock warning, DB wins after boot).
- Deployment guide: prerequisites, RabbitMQ monitoring-user setup (rabbitmqctl commands), TLS/reverse proxy, Postgres backup strategy, upgrade/rollback, pre-prod validation checklist (real Telegram/SMTP sends, Config save round-trip, 24h observation).
- System architecture: modules table (20+ components with phases), data flow (poll → rules → state machine → dispatch), key decisions, deployment topology, failure modes (poll failure, DB down, corrupted config, channel send failures).
- Code standards: naming (snake_case `.py`, kebab-case other), structure (<200 LOC/file), no ORM (asyncpg + parameterized SQL), no destructive API calls, injectable clock for time logic, secrets never in RuntimeConfig, shared matching implementation.
- Development roadmap: phases 1–6 status/effort, v0.1.0 scope notes (Config screen + SMTP as approved additions), post-v0.1.0 backlog (per-queue drilldown, CSV export, silences, message-rate rules), architecture evolution notes (additive-only schema, forward/backward compat), success metrics.
- Project changelog: this file.

---

## Release procedure (not yet executed; ops action)

1. Team: complete 24-hour observation (see deployment-guide section 5).
2. Ops: collect sign-off on findings; update runbook.
3. Ops/Dev: `git tag v0.1.0 && git push origin v0.1.0`.
4. Ops: tag container image with `v0.1.0` (if using registry).
5. Announce to on-call rotation: dashboard URL, Telegram chat for alerts, SMTP relay SLA contact.

---

[v0.1.0]: https://github.com/yourusername/bio-sync-monitor/releases/tag/v0.1.0

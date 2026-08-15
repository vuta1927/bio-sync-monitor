# System Architecture

**Updated:** 2026-08-15 · .NET 10 parity rewrite (Phase 7 cutover; all phases complete)

```
                        ┌──────────────────────────────────────────────┐
                        │  bio-queue-monitor (.NET 10 / ASP.NET Core,  │
┌────────────────┐      │  single service)                            │
│ RabbitMQ cloud │◄─────┤  PollWorker (30–60s) ── Management HTTP API  │
│ /api/queues    │      │     │                                        │
│ (mgmt API)     │      │     ▼                                        │
└────────────────┘      │  RuleEngine ─► AlertLifecycleCoordinator ─► DispatcherWorker ─► Telegram/SMTP (concurrent, per-channel) │
                        │     │               │                        │
                        │     ▼               ▼                        │
                        │  PostgreSQL (snapshots, dlq_events, alerts,  │
                        │              runtime config) via Npgsql+Dapper│
                        │     ▲                                        │
                        │  Razor Pages dashboard + Minimal API + /healthz │
                        └──────────────────────────────────────────────┘
```

## Modules (`src/BioQueueMonitor/`)

| Folder/File | Responsibility |
|---|---|
| `Configuration/SettingsOptions.cs` | env/.env-bound settings, validated on start (`ValidateOnStart`); secrets never logged |
| `Configuration/RuntimeConfig.cs` + `ConfigJson.cs` | DB-editable runtime config model, structurally secret-free |
| `Configuration/ConfigService.cs` | env defaults ⊕ DB overlay, optimistic versioning, degrade-not-crash |
| `Data/MigrationRunner.cs` + `Data/Migrations/*.sql` | versioned idempotent migration runner (embedded SQL resources) |
| `Data/Repositories/*` | Dapper repositories over `NpgsqlDataSource`: snapshots, queue_state, poll_runs, app_config, overrides, alerts, dlq_events, notifications, reports |
| `RabbitMq/RabbitMqManagementClient.cs` | Management API client: `%2F` vhost encoding, `columns=`, pagination, typed errors (GET-only) |
| `RabbitMq/QueueSampleMapper.cs` + `QueueSelector.cs` + `GlobMatcher.cs` | defensive payload mapping; glob/exact queue selection + DLQ pattern flagging |
| `Polling/PollCoordinator.cs` + `PollCycle.cs` | poll cycle orchestration, atomic successful persistence, failure freezing |
| `Polling/PollAdvisoryLock.cs` | Postgres advisory lock — single-flight, cross-instance enforcement |
| `Rules/RuleEngine.cs` | orchestrates enabled rules per cycle; freezes evaluation on poll failure |
| `Rules/NoConsumerRule.cs`, `HighBacklogRule.cs` | state-alert conditions (ready > 0 & 0 consumers; optional backlog threshold) |
| `Rules/DlqGrowthRule.cs` | DLQ arrival detection: publish-counter primary, depth-delta fallback |
| `Rules/ScrapeFailureTracker.cs` | consecutive poll-failure counter, seeded from `poll_runs` at startup |
| `Rules/OverrideResolver.cs` | per-queue override precedence (exact > longer glob > rule-specific > global) |
| `Alerts/AlertStateMachine.cs` + `AlertLifecycleCoordinator.cs` | `pending → firing → resolved`, silent out-of-scope resolution, per-queue `for` override |
| `Alerts/AlertDispatcher.cs` + `NotificationBuffer.cs` | bounded buffer, batch-window flusher (live cfg), retry + persist per channel |
| `Alerts/MessageFormatter.cs` | batch → Telegram/SMTP text, HTML-escaped, VN wording matching the mockup |
| `Alerts/RateLimiter.cs` | async token bucket (Telegram ~20/min) |
| `Alerts/Channels/TelegramChannel.cs` + `TelegramBotApiClient.cs` | Bot API `sendMessage`, 429/retry_after handling, `target_override` for test-send |
| `Alerts/Channels/SmtpChannel.cs` + `SmtpTransport.cs` | MailKit-based SMTP, STARTTLS, plaintext + HTML-alt body, multi-recipient |
| `Alerts/TestSender.cs` | immediate test-send bypassing the batch buffer, 30s per-channel cooldown |
| `Web/Auth/BasicAuthEndpointFilter.cs` + `Pages/Shared/RazorPageBasicAuthFilter.cs` | HTTP Basic auth (constant-time compare) for API endpoints and Razor Pages; `/healthz` stays open |
| `Web/Api/*Endpoints.cs` | Minimal API route groups: queues, DLQ events, alerts, notifications, reports, poll-now, config (CRUD/preview/test-connection/test-message/overrides) — every list endpoint clamps limit/days server-side |
| `Pages/*.cshtml` + `*.cshtml.cs` | 6 server-rendered Razor Pages (Index/Overview, Queues, Dlq, Alerts, Reports, Config) |
| `wwwroot/app.js`, `app.css`, `config.js` | vendored vanilla JS/CSS (no build step, no npm, no CDN) — byte-identical to the prior Python implementation's dashboard assets |
| `Workers/PollWorker.cs`, `DispatcherWorker.cs`, `RetentionWorker.cs` | `BackgroundService` workers driving polling, alert dispatch, daily retention cleanup |
| `Program.cs` | app composition root: options validation → data/alerts/workers DI registration → Razor Pages + Minimal API endpoint mapping |

## Dashboard

- Server-rendered Razor Pages + vanilla JS (no framework, no CDN — `app.js`/`config.js` served from `wwwroot/`)
- Config screen: merge-patch save (`PUT /api/config {data, version}`), optimistic concurrency (409 on stale version), live matched-queues preview reusing the poller's own `QueueSelector`
- Basic auth applied uniformly to Razor Pages (via `RazorPageBasicAuthFilter`) and Minimal API endpoints (via `BasicAuthEndpointFilter`) — both share the same constant-time comparison helper to avoid timing side-channels

## Data flow (implemented)

Every `poll_interval_seconds` (runtime config, hot-reloadable, driven by `PollWorker`): reload `EffectiveConfig` →
fetch `/api/queues` per vhost via `RabbitMqManagementClient` → map + filter → append `queue_snapshots`, upsert
`queue_state`, record `poll_runs` (single transaction — improves on the Python original, see DEV-005 in the
[deviation ledger](../plans/260815-0915-dotnet10-parity-rewrite/deviation-ledger.md)) → `RuleEngine.Evaluate()`:
- poll failed ⇒ **frozen** (no queue rules evaluated; only `monitor_scrape_failed` after N consecutive failures) —
  prevents phantom "resolved" floods on outage
- poll ok ⇒ per-queue overrides resolved once, then `no_consumer_backlog` / `high_backlog` (off by default) /
  `dlq_growth` evaluated; DLQ arrivals persisted to `dlq_events`
- evaluation result → `AlertStateMachine.Reconcile()` (via `AlertLifecycleCoordinator`):
  - `frozen` ⇒ resolution pass skipped entirely (no phantom "resolved" during an outage)
  - condition present ⇒ new alert (`pending` for state rules, `firing` immediately for event rules) or advance
    existing (`pending → firing` after `for` elapses, `firing` repeats after `alert_repeat_interval_minutes`,
    event alerts accumulate `event_total`)
  - condition absent: `pending` ⇒ deleted silently; `firing` with key outside `in_scope_keys` (pattern/override
    change, queue gone) ⇒ resolved **silently**; otherwise resolved normally after a grace period, with a
    notification unless `alert_send_resolved=false`
  - notifications → `NotificationBuffer` → `DispatcherWorker`: buffered, flushed on batch-window/count, formatted
    (`MessageFormatter`, matches the mockup's Telegram preview), rate-limited, sent with retry (1s/3s/9s) —
    failure never advances `last_notified_at` (natural retry next cycle)

Dev note: host may run a native Postgres on 5432 — dev compose maps container Postgres to
`127.0.0.1:15432` (also dodges Windows/Hyper-V excluded port ranges 55xxx).

## Key decisions

- **`TimeProvider` everywhere time matters**: injected via DI (`TimeProvider.System` in production, `FakeTimeProvider` in tests) instead of ad-hoc clocks — every time-dependent module (dispatcher, state machine, rate limiter) takes it as a constructor dependency.
- **`BackgroundService` workers**: `PollWorker`/`DispatcherWorker`/`RetentionWorker` replace the Python lifespan-attached asyncio tasks; `Workers:Enabled=false` (test-only config key) disables them so integration tests can drive `PollCoordinator`/`NotificationBuffer`/`AlertDispatcher` manually without a live tick loop racing the test.
- **Fail fast**: invalid/missing config aborts startup via `ValidateOnStart()` with a named-field error.
- **Two-tier config**: secrets = env only (masked everywhere); non-secret runtime config = DB-backed, editable via dashboard, env values seed first boot. Unchanged from the Python design.
- **DLQ detection**: cumulative `message_stats.publish` counter, not depth delta (ported as-is; parity-tested).
- **Poll failure freezes rule evaluation** to avoid false RESOLVED floods (ported as-is; parity-tested).
- **No ORM**: Dapper + raw parameterized SQL over `NpgsqlDataSource`, matching the Python project's "no ORM" stance (there: asyncpg + raw SQL).
- **Same database schema**: existing PostgreSQL migrations carry over unchanged; the .NET `MigrationRunner` applies the same versioned, idempotent, forward-only SQL files. No table/data rewrite on cutover.

## Deployment

**Docker:** multi-stage build (stage 1: `mcr.microsoft.com/dotnet/sdk:10.0.203` restores + publishes; stage 2: `mcr.microsoft.com/dotnet/aspnet:10.0` runtime, non-root `$APP_UID` user built into the base image — no `useradd` needed).

**Stack:** `docker-compose.yml` defines the `bio-queue-monitor` service (built from the root `Dockerfile`, now the .NET image) + `postgres:16-alpine`. Single replica enforced (`deploy.replicas: 1`) via the same Postgres advisory lock mechanism (`Polling/PollAdvisoryLock.cs`), ported unchanged from the Python original. Service sits behind a reverse proxy (nginx/caddy) terminating TLS — dashboard never exposed plain HTTP.

**Postgres:** either local container (named volume `pgdata:/var/lib/postgresql/data`) or external managed instance (point `DATABASE_URL` at it, remove `postgres` service + `depends_on`).

**Healthcheck:** `GET /healthz` (requires DB connection, always returns HTTP 200; JSON body carries `status: "ok"|"degraded"` — the container `HEALTHCHECK` greps the body, not just the status code, to catch a degraded-but-200 response). Interval 30s, timeout 5s, start-period 20s.

**Logging:** json-file driver, max-size 10m, max-file 3 (rotate after 3 × 10MB = 30MB) — unchanged from the Python stack.

**Migrations:** run automatically at container start (idempotent, forward-only schema, same SQL files as the Python implementation used). Config row (`app_config`) preserved across redeploys and across the Python→.NET cutover.

## Failure modes

| Failure | Impact | Recovery |
|---------|--------|----------|
| Poll fails (RabbitMQ unreachable) | Evaluation frozen, no alerts evaluated, existing alerts not auto-resolved | Poll retries next cycle; after 3 consecutive failures, `monitor_scrape_failed` alert fires |
| Postgres down at startup | Startup fails fast; advisory lock never acquired | Fix DB connectivity, restart container; migrations re-apply (idempotent) |
| Postgres volume lost | Alert/event history wiped | Restore from backup; service self-heals baseline on next poll (no false re-alerts) |
| Config row corrupted | JSON parse error; falls back to env defaults (degrade not crash) | `DELETE FROM app_config; -- restart` resets to env |
| Telegram send fails | Retry 1s/3s/9s; if all fail, `alert_notifications` records status=failed, `last_notified_at` NOT touched | Dispatcher naturally retries next cycle (repeat interval unchanged) |
| SMTP send fails | Same retry + record behavior as Telegram | One channel failing doesn't block the other; each gets separate `alert_notifications` row |
| Config change mid-flush | Settings read fresh each flush cycle (no race, no restart needed) | Change applies to current flush |
| Second instance started | Advisory lock prevents double-poll; idle instance logs warning and sits idle | Kill idle instance; single-instance is enforced |

## Dev environment

`docker-compose.dev.yml`: `postgres:16-alpine` (15432) + `rabbitmq:3.13-management-alpine` (5672/15672). App runs on host via `dotnet run` (or an IDE launch profile) during development. `docker-compose.test.yml` mirrors this for CI/local integration test runs.

## Test infrastructure

- **Unit tests** (`tests/BioQueueMonitor.UnitTests`): xUnit v3, no external dependencies, run via `dotnet test --project tests/BioQueueMonitor.UnitTests/BioQueueMonitor.UnitTests.csproj -c Release`.
- **Integration/E2E tests** (`tests/BioQueueMonitor.IntegrationTests`): `WebApplicationFactory<Program>` against real Postgres/RabbitMQ, mostly via `Testcontainers.PostgreSql`/`Testcontainers.RabbitMq` (ephemeral containers spun up per test run through the Docker socket — see `E2ETestFixture.cs`); a handful of tests also target fixed-port infra (`docker-compose.test.yml` / CI `services:` containers, ports 15432/5672/15672, matching the prior Python job).
- Full local run: build 0 warnings/0 errors, unit 202/202, integration 100/100 (~47s), reproducible twice with zero flakiness.

## Migration history

This service was originally built in Python/FastAPI (phases 1–6, see the [Python implementation plan](../plans/260814-1051-rabbitmq-cloud-queue-monitor/plan.md), retained for historical reference). It was rewritten to .NET 10/ASP.NET Core for parity (see the [.NET 10 parity rewrite plan](../plans/260815-0915-dotnet10-parity-rewrite/plan.md)), preserving database schema, HTTP/API contracts, dashboard behavior, rule/alert semantics, and operational topology. The parity manifest (229/229 Python scenarios mapped: 225 consolidated, 4 recorded as deliberate improvements in the deviation ledger) is enforced as a permanent regression guard via `ContractFixtureTests`.

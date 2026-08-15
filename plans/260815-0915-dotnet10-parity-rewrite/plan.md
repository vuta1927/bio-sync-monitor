---
title: ".NET 10 Parity Rewrite for Bio Queue Monitor"
description: "Replace the completed Python service with a behaviorally compatible .NET 10 implementation while preserving database, API, dashboard, alert, and deployment contracts."
status: complete (repo-local scope; production cutover is an operator action)
priority: P1
effort: 42h
branch: codex/dotnet10-parity-rewrite
tags: [refactor, backend, frontend, database, api, infra, critical]
blockedBy: []
blocks: []
created: 2026-08-15
---

# .NET 10 Parity Rewrite Plan

## Overview

Rewrite the single-process RabbitMQ monitor from Python/FastAPI to .NET 10/ASP.NET Core. Preserve PostgreSQL schema, external HTTP/UI contracts, runtime config semantics, rule/alert behavior, operational topology, and operator-visible wording. Python implementation remains executable specification until parity passes, then is removed before cutover.

**Behavior authority order:** approved requirements/phase plans and mockup -> contract fixtures/tests -> current code. If code contradicts an approved contract, record it in a deviation ledger and fix it with a cross-language regression test; do not blindly port the bug.

## Scope Challenge

- Existing: complete Python implementation, 229 tests, Docker/CI/docs, approved six-screen UI.
- Minimum: language/runtime replacement only. No new rules, auth model, HA, API redesign, Blazor, EF Core, or schema redesign.
- Complexity: broad rewrite across every layer; seven gated phases justified by risk isolation.
- Selected scope: **HOLD** from prior brainstorm — parity 1:1, rewrite now, Python not deployed.

## Architecture Decisions

- .NET 10 LTS, ASP.NET Core Web SDK, C# 14.
- Razor Pages + Minimal API route groups; retain vanilla JS/CSS.
- NpgsqlDataSource + Dapper + existing raw SQL migrations.
- `BackgroundService` workers for polling, dispatch, retention; `TimeProvider` everywhere time matters.
- xUnit, WebApplicationFactory, Testcontainers for Postgres/RabbitMQ.
- Single deployable, single active instance, same advisory-lock key and same database.

## Cross-Plan Dependencies

No blocker. [Python implementation plan](../260814-1051-rabbitmq-cloud-queue-monitor/plan.md) is completed and serves only as behavioral reference.

## Phases

| # | Phase | Status | Effort |
|---|---|---|---|
| 1 | [Freeze contracts and scaffold solution](./phase-01-contract-freeze-and-solution-scaffold.md) | Complete | 5h |
| 2 | [Port database and two-tier configuration](./phase-02-database-and-runtime-configuration.md) | Complete | 6h |
| 3 | [Port RabbitMQ polling and rule engine](./phase-03-rabbitmq-poller-and-rule-engine.md) | Complete | 8h |
| 4 | [Port alert lifecycle and delivery channels](./phase-04-alert-lifecycle-and-delivery.md) | Complete | 7h |
| 5 | [Port API, authentication, and Razor dashboard](./phase-05-api-auth-and-razor-dashboard.md) | Complete | 7h |
| 6 | [Prove behavioral parity with integration and E2E tests](./phase-06-parity-integration-and-e2e-gate.md) | Complete | 6h |
| 7 | [Switch CI and deployment, remove Python, cut over](./phase-07-ci-deployment-cleanup-and-cutover.md) | Complete (repo-local scope; production cutover is an operator action) | 3h |

## Current Execution Progress

**Updated:** 2026-08-15  
**Plan status:** All 7 phases complete within repo-local scope. Production cutover execution (backup, stop old, PR merge, 24h observation, release tag) is an explicit operator action — see phase 7's note.  
**Checklist progress:** 35/36 phase todo items complete (97%); the one remaining item ("execute cutover/observation") requires production access this session does not have.

### Completed

- Phase 1: contracts frozen, solution scaffolded, Windows/Linux gates approved.
- Phase 2: migrations, repositories, bootstrap/runtime configuration and compatibility tests approved; 36/36 .NET and 229/229 Python tests passed at phase exit.
- Phase 3: defensive RabbitMQ payload mapping, Python-compatible queue selection, typed GET-only Management API client, deterministic override resolution and all four rules implemented.
- Phase 3 rule coverage: all 42 mapped Python rule scenarios plus cancellation pass (43/43 scoped tests).
- Phase 3 RabbitMQ unit coverage: mapper, selector, pagination, encoded vhost, bounded errors, timeout/network/parse classification and caller cancellation implemented; subsystem run reached 113/113 unit tests.
- Phase 3: poll cycle, atomic successful persistence, failure freezing, scrape-failure restart seed, process-local single-flight, shared PostgreSQL advisory lock, scheduled worker and retention worker implemented and verified end to end.
- Phase 3: manual polling deliberately improves on the Python behavior by reloading config at cycle start and requiring the same cross-instance advisory lock (DEV-004); successful poll persistence deliberately improves cancellation safety by committing snapshots, queue state and the poll-run record as one transaction (DEV-005).
- Phase 3 full verification gate on the stable tree: locked restore, `dotnet format --verify-no-changes` clean, Release warnings-as-errors build (0 warnings/0 errors), unit tests 113/113, integration tests 10/10 (real RabbitMQ Management API via Testcontainers + PostgreSQL advisory-lock and cancellation/rollback tests), Testcontainers ephemeral containers self-cleaned.
- Phase 3: deviation ledger and parity manifest updated with reviewed evidence (44 Phase-3-scoped Python tests moved pending → consolidated); independent code review completed with one fix applied (CA1711 rename) and one test strengthened (mid-transaction cancellation coverage). See [phase-03 parity/ledger review](./reports/260815-1214-phase-03-parity-and-ledger-review.md).
- Phase 4: alert lifecycle state machine (pending/firing/resolved, dedup, event accumulation, grace/repeat/silent-resolution, frozen-skip), message formatter, notification buffer, dispatcher (concurrent per-channel send, partial-failure isolation, per-channel audit, touch-notified-on-success, 1s/3s/9s retry), Telegram + SMTP channels, Telegram rate limiter, test sender, and full DI wiring (poll cycle -> alert reconciliation -> dispatch worker) all implemented and verified end to end.
- Phase 4: fixed one real gap found during review — Python's startup reconciliation of never-notified firing alerts was missing from the initial port; added and tested.
- Phase 4: fixed one requirement gap during wiring — SMTP/Telegram channels rebuild from live runtime config on every flush (DEV-006) instead of baking host/port/from at DI-singleton construction, so Config-screen edits take effect without restart, per this phase's explicit requirement.
- Phase 4 full verification gate on the stable tree: locked restore, `dotnet format --verify-no-changes` clean, Release warnings-as-errors build (0 warnings/0 errors), unit tests 188/188, integration tests 11/11 (including a new composition-root test proving the full alert+polling DI graph resolves).
- Phase 4: deviation ledger (DEV-006) and parity manifest updated (53 Phase-4-scoped Python tests moved pending -> consolidated; 135/229 total consolidated). See [phase-04 code review and parity report](./reports/260815-1416-phase-04-code-review-and-parity.md).
- Phase 5: Basic auth (constant-time compare, verified no-gap Razor Pages adapter), full read API (queues/dlq/alerts/notifications/reports/poll-now with matching clamps), full config write API (merge-patch, versioning, preview, test-connection/test-message, override CRUD, secret-free by construction), and all six Razor pages with byte-identical JS/CSS assets and every required DOM selector present.
- Phase 5: manually smoke-tested the live app in a browser against real dev Postgres/RabbitMQ — all six pages render correct data, secrets stay masked, manual poll-now works end-to-end, no console errors.
- Phase 5: code review found and fixed two real bugs — `/healthz` was still a placeholder with no DB check (closed DEV-002), and override creation silently defaulted `alerts_enabled` to false when omitted (now matches Python's `true` default).
- Phase 5 full verification gate on the stable tree: locked restore, `dotnet format --verify-no-changes` clean, Release warnings-as-errors build (0 warnings/0 errors), unit tests 200/200, integration tests 77/77.
- Phase 5: deviation ledger updated (DEV-002 resolved, DEV-007 added for one deliberately-unported feature) and parity manifest updated (162/229 consolidated, 4 marked deviation, 63 pending). See [phase-05 code review and parity report](./reports/260815-1543-phase-05-code-review-and-parity.md).
- Phase 6: parity manifest fully closed — 229/229 Python scenarios mapped (225 consolidated, 4 deviation, 0 pending); `ContractFixtureTests` now permanently enforces this as a regression guard.
- Phase 6: new cross-layer E2E suite proves the real production wiring end to end (stuck queue, DLQ, scrape freeze with frozen-evaluation held, restart reconciliation, live config change, silent resolve, override, partial channel failure) against Testcontainers Postgres+RabbitMQ — no production bugs found, two test-infra bugs found and fixed.
- Phase 6 full verification gate: build 0/0, format clean, unit 202/202, integration **100/100 run twice with zero flakiness** (~47s/run, well under the 3-minute CI target).
- Phase 6: built and validated a standalone .NET Docker image (non-root, healthcheck against live DB, correct startup migration ordering, graceful shutdown) and ran a full DB-compatibility rehearsal (Python-created DB -> .NET start/read/write/restart, rollback read-only smoke) — all passed with empirical evidence.
- Phase 7: CI switched to .NET gates (locked restore, format, warnings-as-errors build, unit/integration/E2E, Docker image build + Trivy scan); the Phase 6-validated Docker image promoted to the production `Dockerfile`; compose/`.env.example` confirmed already-compatible; docs (architecture, code standards, deployment guide, roadmap, changelog, README) rewritten from the as-built .NET codebase.
- Phase 7: Python implementation fully removed (`app/`, Python tests/fixtures, `pyproject.toml`, local Python tooling artifacts) — C# test projects and all plan/report history retained. The two `ContractFixtureTests` that compared live against Python now validate their own artifacts' structural integrity instead.
- Phase 7: clean-clone verification passed — a fresh `git clone` builds (0/0), passes all 202 unit tests, and builds the Docker image using only the .NET 10 SDK and Docker.
- Phase 7: everything committed in 5 focused commits on `codex/dotnet10-parity-rewrite` rather than one large diff. See [phase-07 CI/Docker/docs report](./reports/260815-2006-phase-07-ci-docker-docs.md).
- Current application and all test projects compile in Release with warnings as errors, 0 warnings and 0 errors.

### Next

All 7 phases are complete within repo-local scope. What remains is exclusively production-operator work this session has no access to perform:
1. Back up the real production database.
2. Verify no active Python poller instance, then stop it.
3. Push `codex/dotnet10-parity-rewrite`, open a .NET pull request, and close the superseded Python PR as superseded once the .NET PR is ready.
4. Merge, deploy the new image, run migrations/readiness checks, trigger a manual poll, send a test channel message, and smoke-test the dashboard/config screens.
5. Observe for 24h (no duplicate/missed alerts), then tag a release and sign off.

## Phase Dependencies

`1 -> 2 -> 3 -> 4 -> 5 -> 6 -> 7`. Sequential: each phase establishes contracts consumed by the next. Test-port work occurs in every phase; phase 6 is final cross-layer proof, not deferred testing.

## Global Success Criteria

- All parity-manifest entries mapped and green; no unexplained skipped tests.
- Existing database upgrades in place with no table/data rewrite; rollback rehearsal documented.
- Endpoint JSON/status/header contracts and six page routes remain compatible with existing JS/CSS.
- No duplicate/false alerts across restart, failure, config change, or channel partial failure.
- Secrets absent from runtime config, DB, responses, HTML, logs, test artifacts, and image layers.
- Restore, warnings-as-errors build, format verification, all tests and Docker healthcheck green.
- Python runtime/source/dependencies removed only after phase 6; historical plan/reports retained.
- Every runtime-editable setting, including SMTP host/port/from/recipients and channel toggles, takes effect without restart as documented.

## Out of Scope

- New rules, per-user identity, OAuth, HA, scaling, Prometheus, Blazor/SPA, EF Core, NativeAOT, schema redesign, production feature additions.

## Key Risks

- Semantic drift hidden by language idioms: mitigate with golden contracts and test manifest.
- Two pollers touching same environment: no dual-run; controlled stop/start cutover.
- JSON naming/null/date differences: lock snake_case and UTC ISO-8601 in phase 1.
- Dapper JSONB/array/underscore mapping: repository integration tests before business layers.
- Worker shutdown/races: cancellation tokens and forced-cancellation tests.

## References

- [Platform research](./research/platform-and-migration-research.md)
- [Parity inventory](./reports/codebase-parity-inventory.md)
- [Current architecture](../../docs/system-architecture.md)
- [Approved dashboard mockup](../260814-1051-rabbitmq-cloud-queue-monitor/visuals/dashboard-mockups.html)

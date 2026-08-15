# Phase 06 — Parity Integration and E2E Gate

## Context Links

- [Plan](./plan.md) | [Parity inventory](./reports/codebase-parity-inventory.md) | [Python tests](../../tests/)

## Overview

- **Priority:** P1
- **Status:** Complete
- **Effort:** 6h
- Close the parity manifest and prove .NET against real disposable infrastructure and an existing database snapshot.

## Requirements

- Every Python scenario maps to C# or a reviewed equivalent.
- Testcontainers Postgres 16 + RabbitMQ management; deterministic cleanup; no production credentials.
- WebApplicationFactory replaces external channels and hosted scheduling with fakes.
- E2E: stuck queue, DLQ, scrape freeze, restart, runtime config, silent resolve, override, partial channel failure.
- Compatibility: Python-created DB -> .NET start/read/write/restart; rollback read-only smoke.
- Image test: non-root, health, graceful stop, startup migration ordering.

## Architecture

Share containers by collection, reset resources per test. Disable parallel tests sharing advisory lock or RabbitMQ names. Keep units parallel.

## Related Files

- **Create/complete:** integration fixtures, E2E, contract/security tests, parity report.
- **Modify:** parity statuses only with evidence.
- **Delete:** none before gate.

## Implementation Steps

1. Audit all 229 mappings; reject unexplained skips/xfail.
2. Run repository/migration/config/RabbitMQ integration.
3. Run poll-to-alert-to-fake-channel E2E with fake time.
4. Run HTTP/HTML golden and security suites.
5. Build/run image and inspect user/layers/health/shutdown.
6. Execute DB compatibility/rollback rehearsal; publish report.

## Todo

- [x] Close parity manifest
- [x] Pass real-infra integration
- [x] Pass cross-layer E2E
- [x] Pass API/UI/security golden tests
- [x] Pass DB/image/cutover rehearsal

## Progress Evidence

- Parity manifest fully closed: 229/229 Python scenarios mapped — 225 consolidated with verified C# evidence, 4 marked `deviation` (DEV-006/DEV-007, both documented deliberate improvements). Zero pending, zero unexplained skips. `ContractFixtureTests` enforces the manifest's structural invariants (229 total, every Python test mapped, valid statuses) as a permanent regression guard.
- New cross-layer E2E suite (8 files, `tests/BioQueueMonitor.IntegrationTests/E2E*.cs`) exercises the real production wiring end to end against Testcontainers Postgres + RabbitMQ: stuck queue, DLQ growth, scrape freeze (with frozen-evaluation held during the failure window), startup reconciliation after restart, live runtime config change, silent out-of-scope resolve, per-queue override, and partial channel failure with touch-notified-on-partial-success — all through the real `PollCycle`/`RuleEngine`/`AlertLifecycleCoordinator`/`AlertDispatcher` graph, not narrower unit-level fakes. Found and fixed two real test-infra bugs along the way (RabbitMQ stats-collector race, cross-test vhost/DB contamination) — no production-code bugs found.
- Full verification gate green and flake-checked: locked restore, `dotnet format --verify-no-changes` clean, Release warnings-as-errors build (0/0), unit tests 202/202, integration tests **100/100 run twice consecutively with zero flakiness**, ~47s per run (well under the 3-minute CI target).
- Built and validated a standalone `.NET` Docker image (`Dockerfile.dotnet`, not yet wired into deployment — that's Phase 7): non-root user confirmed, healthcheck correctly transitions healthy/unhealthy based on live Postgres reachability, startup migration ordering confirmed (all 5 migrations apply before Kestrel starts listening, no re-migration on restart), graceful `docker stop` exits cleanly.
- DB compatibility rehearsal: seeded a Postgres to simulate a Python-created database (config version, queue state, an active firing alert), confirmed the .NET app starts cleanly against it, reads all seeded data correctly through real API endpoints, writes new data successfully, and preserves everything across a stop/start restart. Rollback read-only smoke via raw `psql` confirmed zero schema drift from the 5 shared migration files.
- One item investigated and confirmed as correct parity, not a bug: the .NET host currently crashes (fails fast) if Postgres is unreachable at startup — verified this exactly matches Python's `app/main.py` lifespan, which also has no try/except around `create_pool`/`run_migrations` and fails startup the same way.
- Reports: [manifest closure](./reports/260815-1638-phase-06-manifest-closure.md), [E2E tests](./reports/260815-1641-phase-06-e2e-tests.md), [Docker/DB compatibility](./reports/260815-1657-phase-06-docker-and-db-compatibility.md).

## Success Criteria

- Zero failed/skipped/xfail parity tests; consolidations reviewed.
- CI target under 3 minutes or split/caching documented without weaker gates.
- Existing DB retains rows/config/version/active alerts across restart.
- Automated tests cause no real Telegram/SMTP side effects.

## Risks and Security

- Wait on explicit container health, never sleeps; capture logs on failure.
- Compatibility snapshot synthetic only.
- Secret-scan test outputs/artifacts.

## Unresolved Questions

- None.

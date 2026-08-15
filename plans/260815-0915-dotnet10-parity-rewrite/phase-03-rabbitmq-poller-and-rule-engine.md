# Phase 03 — RabbitMQ Poller and Rule Engine

## Context Links

- [Plan](./plan.md) | [Current poller](../../app/poller/poll_service.py) | [Current rules](../../app/rules/)

## Overview

- **Priority:** P1
- **Status:** Complete
- **Effort:** 8h
- Port Management API client, queue selection, poll persistence, overrides and all rules with exact lifecycle inputs.

## Requirements

- Typed `HttpClient`: Basic auth, TLS option, timeout, pagination, `%2F` vhost, defensive mapping, bounded errors.
- Poll worker: `TimeProvider`, single-flight semaphore, same advisory-lock ID, manual trigger.
- One `EffectiveConfig` snapshot per cycle; reload at cycle start.
- Preserve glob/exact selection, previous state, publish-counter reset/fallback.
- Rules: no-consumer, high backlog, DLQ growth, scrape failure, override precedence.
- Poll failure freezes queue evaluation/resolution while scrape-failure condition progresses.

## Architecture

`PollWorker -> PollCycle -> RabbitMqManagementClient -> QueueSelector -> repositories -> RuleEngine -> EvaluationResult`.

`PollCycle` callable independently from scheduling for tests/manual poll. Worker owns timing only.

## Related Files

- **Create:** `RabbitMq/*.cs`, `Polling/*.cs`, `Rules/*.cs`, tests.
- **Reference:** Python poller/client/filter/rules and payload fixtures.
- **Delete:** none.

## Implementation Steps

1. Port queue DTO mapper and selector with tables.
2. Implement typed client and real RabbitMQ integration tests.
3. Port override resolver and four rules by behavior.
4. Implement poll orchestration, persistence order, failure recording, lock and manual single-flight.
5. Add cancellation-aware hosted worker.
6. Compare evaluation-result fixtures and port all related tests.

## Todo

- [x] Port payload mapper and queue selector
- [x] Implement Management API client
- [x] Port overrides and rules
- [x] Implement poll cycle and worker
- [x] Verify frozen failure/restart behavior

## Progress Evidence

- Mapper/selector/client and rules are implemented; production and unit-test projects compile clean with warnings as errors.
- Rule subsystem passes 43/43 scoped tests, covering all 42 mapped Python scenarios plus cancellation.
- RabbitMQ subsystem passes the stable 113/113 unit suite; frozen-evaluation behavior covered directly by `RuleEngineTests`/`PollCycleTests`, restart-seed behavior by `ScrapeFailureTrackerTests.SeededCounterSurvivesRestart`.
- Poll cycle, atomic persistence, advisory lock, manual/scheduled coordination, tracker initialization and retention worker are implemented and verified end to end.
- Full verification gate passed on the stable tree: locked restore, `dotnet format --verify-no-changes` (0 violations), Release build with warnings-as-errors (0 warnings/0 errors), unit tests 113/113, integration tests 10/10 — including real RabbitMQ Management API tests (overview, queue listing, DLQ handling via Testcontainers) and PostgreSQL advisory-lock mutual-exclusion/reentrancy plus cancellation/rollback tests against `PollPersistence.PersistSuccessAsync` (`tests/BioQueueMonitor.IntegrationTests/PollPersistenceAndAdvisoryLockTests.cs`).
- One build-blocking analyzer issue (CA1711 on the xUnit collection-fixture class name) was found and fixed by rename; independent code review found no other issues in the new/changed test files.
- Deviation ledger updated with DEV-004 (manual poll trigger now requires the cross-instance advisory lock and reloads config) and DEV-005 (successful poll persistence now atomic across snapshots/state/poll-run) — both deliberate, verified improvements over the Python original.
- Parity manifest updated: all 44 in-scope Python tests for this phase's files (queue_filter, mgmt_client, no_consumer_rule, high_backlog_rule, dlq_growth_rule, override_resolver, poll_service) moved `pending` → `consolidated` with verified C# evidence. See [phase-03 parity/ledger review](./reports/260815-1214-phase-03-parity-and-ledger-review.md).

## Success Criteria

- All mapper/filter/rule/poller scenarios have C# equivalents.
- Real RabbitMQ payloads parse across vhosts/pagination.
- Two instances sharing DB: only lock owner polls.
- Cancellation exits cleanly without partial corrupt state.

## Risks and Security

- Normalize timeout/cancellation without leaking auth/body.
- Production RabbitMQ client remains GET-only.
- Classify network, HTTP, parse and cancellation failures.

## Unresolved Questions

- None.

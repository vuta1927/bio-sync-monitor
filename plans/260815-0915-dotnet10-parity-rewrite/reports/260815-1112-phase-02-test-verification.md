---
type: tester
date: 2026-08-15
scope: .NET 10 parity rewrite phase 02
status: passed-with-gaps
---

# Phase 02 Test Verification

## Summary

- Definitive corrective-cycle Windows gates pass: 265/265 tests, 0 failed, 0 skipped.
- .NET migration/config/repository integration uses isolated PostgreSQL 16 Testcontainers.
- Python executable specification remains green: 229/229.
- Phase 2 parity evidence is consolidated for all 38 applicable Python tests.
- No blocking defect remains. Coverage instrumentation and focused method/error-path gaps prevent a
  numeric coverage sign-off only.

## Diff-Aware Scope

- **Mode:** full. Explicitly requested; config, migrations, DI, repositories, and test infrastructure
  also trigger automatic full-suite escalation.
- **Analyzed:** 33 Phase 2-relevant files: 27 implementation/composition files, 5 .NET test files,
  `.gitignore`.
- **Changed:** `Configuration/*.cs`, `Data/**/*.cs`, five embedded migrations, `Program.cs`, project
  composition, tests, `.gitignore`.
- **Mapped:** settings/DSN to `SettingsOptionsTests`; config model/service/repository to
  `ConfigServiceTests` + `DatabaseCompatibilityTests`; migrations/repositories to
  `ContractFixtureTests` + `DatabaseCompatibilityTests`; composition to
  `CompositionRootSmokeTests` (Strategies B/C/D).
- **Unmapped:** no focused test for `MigrationStartupService`; several repository method paths listed
  below. `.gitignore` verified manually with `git check-ignore`.
- **Ran:** 265/265 tests full-suite: 265 passed, 0 failed, 0 skipped.

## Test Results Overview

| Suite | Total | Passed | Failed | Skipped | Duration |
|---|---:|---:|---:|---:|---:|
| .NET unit (MTP) | 33 | 33 | 0 | 0 | 1.044s assembly |
| .NET integration (MTP) | 3 | 3 | 0 | 0 | 5.475s assembly |
| Python unit/integration/e2e/security | 229 | 229 | 0 | 0 | 8.06s |
| **Total** | **265** | **265** | **0** | **0** | **15.42s runner time** |

- Repeated pre-finalization passes produced identical green counts at each tree revision; no immediate
  flakiness or state-order dependency observed.
- Testcontainers resources after 15-second cleanup grace: 0.
- Shared compose PostgreSQL/RabbitMQ services intentionally retained; they predated verification.

## Coverage Metrics

| Metric | Value | Threshold | Status |
|---|---:|---:|---|
| Lines | Not measured | 80% | GAP |
| Branches | Not measured | 70% | GAP |
| Functions | Not measured | 80% | GAP |

- MTP exposes no registered code-coverage extension; `dotnet-coverage` unavailable.
- Python environment lacks `coverage.py`/pytest-cov.
- Green tests therefore prove exercised scenarios, not numeric coverage compliance.

## Failed Tests

- None.

## Error and Edge-Case Coverage

Covered:

- Missing/invalid bootstrap settings with sanitized errors.
- Pydantic-compatible boolean forms; immutable runtime collections.
- PostgreSQL URI escaped credentials, pool parity defaults/overrides, TLS certificate/target-session
  options, and libpq `sslmode` names including `verify-ca`/`verify-full`.
- DB overlay precedence, missing keys, unknown/secret removal, invalid/corrupt/JSON-null/typed-null
  fallback, sanitized incompatible-value validation, unreachable DB cache, actor/version persistence,
  fake and live stale-write conflicts.
- Byte-identical migrations, session-locked concurrent first run, idempotent rerun, exact
  schema/index inventory, repository-family round-trips, 250-row NpgsqlBatch writes, non-UTC timestamp
  normalization.
- Parity manifest: 38 Phase 2 entries `consolidated`, each with evidence; 191 future-phase entries
  remain `pending`.

Gaps:

- [!] No focused test for `MigrationStartupService.cs` startup ordering/failure propagation.
- [!] No rollback assertion for a failed migration or failed transactional batch.
- [!] No cancellation test during DB open/query/transaction.
- [!] Unexercised C# methods: `QueueStateRepository.DeleteAbsentSinceAsync`; DLQ filtered/count/daily
  queries; Alert update/delete/firing/history/filter/count queries; weekly report query.
- [!] No .NET log-capture assertion proving exception/log paths cannot emit secret values.
- [!] Migration test creates schema with .NET's byte-identical scripts; no separately provisioned
  Python-created phase-6 database fixture is opened.

## Performance Metrics

- Locked restore: 0.985s; format verification: 5.280s; Release build: 1.226s.
- .NET MTP runner: 6.136s; integration duration dominated by PostgreSQL container startup.
- Python runner: 9.286s from immediately prior config-compatible pass; slowest test/setup: 0.59s.
- Ruff: 0.720s. No suspicious >5s application-level test.

## Build Status

- **Locked restore:** PASS, 3/3 projects resolved from lock files.
- **Format:** PASS, severity-info, no changes required.
- **Release build:** PASS, 0 warnings, 0 errors, warnings treated as errors.
- **Ruff:** PASS.
- **Python warning:** one non-blocking Starlette/httpx deprecation warning from dependency code.
- **Git visibility:** PASS after fix from broad `data/` ignore to root-scoped `/data/`; all 20
  `src/BioQueueMonitor/Data` files visible, 0 ignored.

## Critical Issues

- None unresolved.
- During QA/corrective cycles, data-directory ignore, PostgreSQL URI parity, typed-null config,
  runtime immutability, Pydantic booleans, timestamp normalization, migration concurrency,
  batching, schema inventory, and live conflict risks were fixed or covered, then all gates rerun.

## Commands

```powershell
dotnet restore BioQueueMonitor.slnx --locked-mode --force-evaluate
dotnet format BioQueueMonitor.slnx --verify-no-changes --severity info --no-restore
dotnet build BioQueueMonitor.slnx --configuration Release --no-restore -warnaserror
dotnet test --solution BioQueueMonitor.slnx --configuration Release --no-build --no-restore
python -m pytest -ra --durations=10
python -m ruff check .
```

## Recommendations

1. **P1:** Add MTP and pytest coverage collectors; enforce 80% line / 70% branch minimums in CI.
2. **P1:** Add PostgreSQL integration cases for unexercised repository methods, rollback,
   cancellation, startup migration failure, and .NET secret-safe log capture.
3. **P2:** Add a Python-created database snapshot/fixture compatibility test, independent of embedded
   .NET migration execution.
4. **P2:** Plan migration from deprecated Starlette `httpx` TestClient compatibility layer.

## Next Steps

1. Approve Phase 2 behavioral parity with numeric coverage deferred, if acceptable.
2. Schedule uncovered repository/error-path tests before Phase 6 parity gate.
3. Add coverage collectors to the CI phase where thresholds become enforceable.

## Unresolved Questions

- Is numeric coverage required before Phase 2 approval, or deferred to Phase 6 CI instrumentation?
- Must the Python-created database fixture be added now, or can byte-identical migrations plus exact
  schema/index inventory remain the Phase 2 compatibility proof?

STATUS: PASS WITH GAPS — all executable gates green; coverage and focused edge-path work remains.

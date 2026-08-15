# Phase 02 — Database and Runtime Configuration

## Context Links

- [Plan](./plan.md) | [Current migrations](../../app/db/migrations/) | [Runtime config](../../app/config/runtime_model.py)

## Overview

- **Priority:** P1
- **Status:** Complete
- **Effort:** 6h
- Port migration runner, repositories, env settings and DB-backed runtime config without schema or precedence changes.

## Requirements

- Singleton `NpgsqlDataSource`; connection per operation.
- Execute unchanged SQL files transactionally and track same filename in `schema_migrations`.
- Port repository surfaces with parameters and cancellation tokens.
- Preserve env names/validation; startup fails on missing required bootstrap values.
- Runtime record has no secrets. Missing keys use env seed; unknown keys ignored; corrupt/unreachable DB keeps safe fallback/cache behavior.
- Preserve optimistic version update and actor audit.

## Architecture

- `SettingsOptions`: env-only/bootstrap, validate on start.
- `RuntimeConfig`: immutable secret-free record with explicit validation.
- `EffectiveConfig`: runtime snapshot + version + source.
- `ConfigService`: synchronized cached snapshot; immutable shared state.
- JSONB handled as `JsonDocument`/serialized text at repository boundary initially.

## Related Files

- **Create:** `Config/*.cs`, `Data/MigrationRunner.cs`, `Data/Repositories/*.cs`, embedded migrations, tests.
- **Reference:** Python config/repositories/migrations.
- **Delete:** none.

## Implementation Steps

1. Copy migrations byte-for-byte; sort ordinally.
2. Implement transactional runner before workers start.
3. Implement Dapper repositories with explicit aliases and JSONB/array mapping.
4. Bind env options and cross-field rules.
5. Implement config seed/load/reload/merge-patch/save conflict.
6. Port tests; integration-test existing Python-created DB and idempotency.

## Todo

- [x] Port unchanged migrations and runner
- [x] Implement Npgsql/Dapper repositories
- [x] Implement validated env options
- [x] Implement secret-free runtime config service
- [x] Prove old DB/config compatibility

## Success Criteria

- Existing phase-6 DB opens and repositories round-trip.
- Migration rerun changes nothing; schema/index inventory matches.
- Missing/unknown/corrupt config and 409 conflict match Python.
- Secret-leak tests pass across serialization/log/exception paths.

## Risks and Security

- Dapper mapping: explicit aliases + integration tests.
- Never log DSN, passwords, tokens or raw options dump.
- Parameterized SQL only.

## Verification Evidence

- [Phase 02 test verification](./reports/260815-1112-phase-02-test-verification.md): locked restore, format, warnings-as-errors build, 36/36 .NET tests, 229/229 Python tests, zero skips.
- [Phase 02 code review](./reports/260815-1131-phase-02-code-review.md): spec, quality, and adversarial stages pass; 9.7/10; no remaining findings.
- Parity manifest: 38 Phase 2 entries consolidated with concrete .NET evidence; 191 later-phase entries remain pending.

## Unresolved Questions

- None.

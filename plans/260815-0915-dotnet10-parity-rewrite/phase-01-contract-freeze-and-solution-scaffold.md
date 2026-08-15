# Phase 01 — Contract Freeze and Solution Scaffold

## Context Links

- [Plan](./plan.md) | [Research](./research/platform-and-migration-research.md) | [Parity inventory](./reports/codebase-parity-inventory.md)

## Overview

- **Priority:** P1
- **Status:** Complete
- **Effort:** 5h
- Establish compilable .NET 10 solution and machine-readable parity baseline before porting behavior.

## Requirements

- Create solution, pinned `global.json`, app project, unit and integration test projects.
- Packages: Dapper, Npgsql, MailKit; test-only xUnit, WebApplicationFactory, Testcontainers, FakeTimeProvider.
- Enable nullable, deterministic builds, warnings as errors, analyzers and package locks.
- Create sanitized contract fixtures from current APIs, runtime config, messages and RabbitMQ payloads.
- Create parity manifest listing all 229 Python tests and target C# tests/status.
- Create deviation ledger for contradictions among approved plan/docs, tests, and current code; authority follows `plan.md`.
- Change Dapper/Razor/same-repo/Basic defaults only through ADR before phase exit.

## Architecture

```text
src/BioQueueMonitor/                    ASP.NET Core executable
tests/BioQueueMonitor.UnitTests/        pure and mocked-boundary tests
tests/BioQueueMonitor.IntegrationTests/ Postgres/RabbitMQ/WebApplicationFactory
contracts/                              sanitized JSON/HTML/message fixtures
```

One app project; folders/namespaces by domain. Avoid speculative class-library splitting. `Program.cs` is composition root only.

## Related Files

- **Create:** solution/project files, `Directory.Build.props`, `global.json`, `contracts/`, parity manifest.
- **Retain:** `app/`, `tests/`, `pyproject.toml` until phase 7.
- **Modify:** `.gitignore`, `.editorconfig` only if required.

## Implementation Steps

1. Capture routes, JSON casing/null/date handling, status codes, auth challenge, selectors, alert text and defaults.
2. Create `codex/dotnet10-parity-rewrite` from commit `59454ed` so the complete phase-6 Python implementation remains available as reference; do not merge PR #1.
3. Scaffold Web SDK app and two test projects; lock package versions.
4. Register Razor, route groups, health checks, options validation and test-disabled worker placeholders.
5. Define records/interfaces only when immediately consumed.
6. Add parity manifest, deviation ledger and fixture validation test.
7. Verify clean restore/build/test on Windows and Linux SDK container.

## Todo

- [x] Freeze sanitized contracts and parity manifest
- [x] Record and resolve source-of-truth deviations
- [x] Scaffold .NET 10 solution and package locks
- [x] Configure analyzers, nullable, warnings-as-errors
- [x] Add composition-root smoke test
- [x] Record ADR for any changed default (not required; no architecture default changed)

## Success Criteria

- Locked restore, build and smoke tests pass.
- Python suite remains runnable; no source deletion.
- Every endpoint and Python test appears in parity artifacts.

## Risks and Security

- Golden fixtures can leak credentials: synthetic values + secret-pattern scan.
- Package drift: commit lock files; update deliberately.
- Do not bind public ports in test host.

## Unresolved Questions

- None.

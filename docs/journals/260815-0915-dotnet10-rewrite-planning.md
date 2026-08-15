---
title: ".NET 10 Rewrite Planning"
created: 2026-08-15
tags: [planning, architecture, dotnet, migration]
---

# .NET 10 Rewrite Planning

## Context

Team chose immediate parity rewrite from Python to .NET 10 for stack standardization and maintainability. Python phase 1–6 implementation is complete but will not be deployed.

## What Happened

- Audited current architecture, 18 APIs, 6 pages, 5 migrations and 229 tests.
- Verified .NET 10 LTS and local SDK availability.
- Selected ASP.NET Core, Razor Pages, Dapper/Npgsql, MailKit, TimeProvider, xUnit and Testcontainers.
- Created seven-phase gated migration plan with contract freeze, continuous test porting, DB compatibility rehearsal and controlled cutover.
- Red-team review corrected unsafe test-directory deletion, endpoint count, branch-base ambiguity, runtime SMTP config risk and bug-parity ambiguity.

## Decisions

- Preserve schema, routes, JSON, UI assets, env names and behavior.
- Approved requirements outrank current code when code contains a documented bug; deviations require ledger + regression test.
- No dual-run against the same environment.
- Remove Python only after parity gate; retain history and evidence.

## Next

- Start phase 1 with contract fixtures, parity manifest and `codex/dotnet10-parity-rewrite` from commit `59454ed`.

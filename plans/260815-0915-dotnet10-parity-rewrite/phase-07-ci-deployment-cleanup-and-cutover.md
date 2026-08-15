# Phase 07 — CI, Deployment, Cleanup, and Cutover

## Context Links

- [Plan](./plan.md) | [Deployment guide](../../docs/deployment-guide.md) | [Current CI](../../.github/workflows/ci.yml)

## Overview

- **Priority:** P1
- **Status:** Pending
- **Effort:** 3h
- Switch repository/deployable to .NET only after phase 6; preserve rollback evidence and history.

## Requirements

- CI: .NET 10 locked restore, format, warnings-as-errors build, unit/integration/E2E and image build.
- Multi-stage `sdk:10.0` -> `aspnet:10.0`, non-root, no SDK in runtime, health and graceful SIGTERM.
- Compose topology/env names/ports/log rotation/restart remain compatible.
- Update README/architecture/standards/deployment/roadmap/changelog from as-built .NET.
- Remove Python app/tests/dependencies only after parity approval; retain historical plans/reports.
- No dual-run. Backup, stop old, start .NET, smoke, observe, rollback on failure.

## Architecture

Cutover: backup -> verify no active poller -> stop old -> start .NET -> migrations/readiness -> manual poll -> test channel -> dashboard/config smoke -> observation.

## Related Files

- **Modify:** Dockerfile, compose, CI, `.env.example`, README/docs.
- **Delete:** `app/`, Python `.py` tests/fixtures under `tests/`, `pyproject.toml`, Python-only configs after parity archive. Preserve `tests/BioQueueMonitor.*` C# projects.
- **Retain:** .NET migrations, plans/reports, mockup, env names.

## Implementation Steps

1. Replace CI with .NET gates and image scan.
2. Replace Docker/compose health and verify non-root.
3. Update docs and .NET patch policy.
4. Archive parity evidence; delete Python; prove clean clone.
5. Close superseded Python PR #1 only when .NET PR is ready; open .NET PR.
6. Execute backup/cutover/manual checklist/24h observation; tag after signoff.

## Todo

- [ ] Switch CI and Docker
- [ ] Update operator/developer docs
- [ ] Archive parity and remove Python runtime
- [ ] Run clean-clone verification
- [ ] Execute cutover/observation

## Success Criteria

- Fresh clone needs only .NET 10 SDK + Docker.
- CI/image green, non-root and healthy.
- Same env/config/dashboard workflows.
- Rollback rehearsal passes; observation has no duplicate/missed alerts.
- Python PR closed as superseded; .NET PR merged; release tagged after signoff.

## Risks and Security

- Never delete reference before phase 6 gate/archive.
- Never commit env, dumps, tokens, SMTP credentials or generated secrets.
- Pin/review base images/packages; block critical vulnerabilities.

## Unresolved Questions

- Production access, real channel credentials, cutover timing and 24h signoff are operator actions.

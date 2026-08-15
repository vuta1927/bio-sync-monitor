# Phase 07 — CI, Deployment, Cleanup, and Cutover

## Context Links

- [Plan](./plan.md) | [Deployment guide](../../docs/deployment-guide.md) | [Current CI](../../.github/workflows/ci.yml)

## Overview

- **Priority:** P1
- **Status:** Complete (repo-local scope; production cutover execution is an operator action — see note at bottom)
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

- [x] Switch CI and Docker
- [x] Update operator/developer docs
- [x] Archive parity and remove Python runtime
- [x] Run clean-clone verification
- [ ] Execute cutover/observation — operator action, not done in this session (see note below)

## Progress Evidence

- CI (`.github/workflows/ci.yml`) replaced with .NET gates: locked restore, `dotnet format --verify-no-changes`, warnings-as-errors Release build, unit + integration/E2E test jobs (same Postgres/RabbitMQ service-container ports the Python job used), and a Docker image build + Trivy vulnerability scan job.
- The Phase 6-validated `Dockerfile.dotnet` was promoted to the production `Dockerfile` (multi-stage `sdk:10.0.203`→`aspnet:10.0`, non-root, real `/healthz`-based healthcheck); the old Python Dockerfile content and the now-redundant `Dockerfile.dotnet` are gone.
- `docker-compose.yml`/`docker-compose.dev.yml`/`docker-compose.test.yml`/`.env.example` needed no functional changes — topology, ports, and env var names were already .NET-compatible (DEV-003); only a stale source-path comment was fixed.
- Docs rewritten from the as-built .NET codebase: `docs/system-architecture.md`, `docs/code-standards.md`, `docs/deployment-guide.md`, `docs/development-roadmap.md`, `docs/project-changelog.md`, `README.md` — prior Python-era history preserved, not deleted.
- Python fully removed: `app/`, all Python `tests/*.py`/fixtures, `pyproject.toml`, local `.venv`/`.pytest_cache`/`.ruff_cache`, and the now-dead Python entries in `.gitignore`/`.dockerignore`. The C# test projects and all plan/report history are retained. `ContractFixtureTests`' two Python-comparison tests were updated to validate structural integrity of their own artifacts instead of a live Python target that no longer exists.
- Clean-clone verification: a fresh `git clone` of this branch into an empty directory builds (0 warnings/0 errors), passes all 202 unit tests, and builds the Docker image successfully — needing only the .NET 10 SDK and Docker, no Python toolchain.
- Everything committed in 5 focused commits on `codex/dotnet10-parity-rewrite` (checkpoint of the full .NET implementation, then CI/Docker/docs, then the Python removal) rather than one large diff, so the cutover has a clean, reviewable history.
- Reports: [CI/Docker/docs cutover](./reports/260815-2006-phase-07-ci-docker-docs.md).

**Note on the remaining checklist item and phase-07's "Unresolved Questions":** this phase's own plan text is explicit that "production access, real channel credentials, cutover timing, and 24h signoff are operator actions." There is no live production deployment or PR reachable from this session, so the following are intentionally NOT executed and remain for a human operator: backing up the real production database, stopping any currently-running Python instance, opening/merging a GitHub pull request, running the actual 24-hour post-cutover observation window, and tagging a release. Everything that *can* be validated without production access — CI definition, Docker image, docs, Python removal, clean-clone build — is done and verified above.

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

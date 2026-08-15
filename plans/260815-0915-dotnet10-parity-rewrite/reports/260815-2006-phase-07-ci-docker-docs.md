# Phase 07 — CI, Docker, Docs (devops-architect)

Scope: CI workflow, Docker/compose, documentation only. No Python deletion (separate step by coordinating session). No `src/BioQueueMonitor/**`, `tests/BioQueueMonitor.*/**`, `plans/**` touched.

## Task 1 — CI (`.github/workflows/ci.yml`)

Replaced Python (ruff/pytest) pipeline with .NET equivalent, same filename/trigger branches (`main`/`dev`):

- **format**: `dotnet restore --locked-mode` (locked, since `Directory.Build.props` sets `RestorePackagesWithLockFile=true` and all 3 `packages.lock.json` files are committed) → `dotnet format BioQueueMonitor.slnx --verify-no-changes --no-restore`.
- **build**: locked restore → `dotnet build BioQueueMonitor.slnx -c Release` (warnings-as-errors already baked into `Directory.Build.props`, so any regression fails the build itself) → uploads build output as an artifact consumed by later jobs (avoids rebuilding 3x).
- **unit**: `dotnet test --project tests/BioQueueMonitor.UnitTests/BioQueueMonitor.UnitTests.csproj -c Release --no-build` (`needs: build`).
- **integration**: same pattern against `tests/BioQueueMonitor.IntegrationTests`, `needs: build`. GH Actions `services:` blocks for Postgres 16 (port 15432→5432) and RabbitMQ management (5672/15672) — same ports/images as the old Python job, since a handful of integration tests target fixed endpoints (docker-compose.test.yml-equivalent). The bulk of the suite (`DatabaseCompatibilityTests`, `RabbitMqLiveTests`, `E2E*Tests`, `CompositionRootSmokeTests`) uses `Testcontainers.PostgreSql`/`Testcontainers.RabbitMq` internally (confirmed by reading `E2ETestFixture.cs`) — self-contained, spin their own ephemeral containers via the Docker socket, need no CI-job-level env vars; ubuntu-latest has Docker available by default. Kept the same `DATABASE_URL`/`RABBITMQ_*` env vars the Python job set, for the fixed-endpoint tests.
- **image**: `needs: [unit, integration]` — `docker build -f Dockerfile .` (the promoted .NET Dockerfile) + `aquasecurity/trivy-action@0.29.0` scanning for CRITICAL/HIGH vulnerabilities (`exit-code: 1`, `ignore-unfixed: true`). This satisfies phase-07's "image build and scan" requirement without over-engineering (no registry push, no SBOM — out of scope here).
- Left the other 6 untracked template workflow files completely untouched (not read, not referenced).
- Did NOT restructure into a single `dotnet test` call across both projects — kept unit/integration as separate parallel jobs (both `needs: build`) so unit-test failures surface fast without waiting on the (slower, service-container-dependent) integration job; total wall time should still be well under 3 minutes given the local integration suite runs in ~47s and unit in ~2s.
- **Verified locally**: `dotnet restore --locked-mode` succeeds; `dotnet test --project ... --no-build` on the unit project passes 202/202 in ~1.7s; `docker run rhysd/actionlint:latest` against the file exits 0 (no lint errors).

## Task 2 — Docker/compose

- **Promoted `Dockerfile.dotnet` → root `Dockerfile`** (`git mv`, so history is preserved as a rename rather than delete+add). Removed the old Python `Dockerfile` content entirely — `Dockerfile.dotnet` no longer exists.
  - Updated the file's header comment (removed the "NOT wired into docker-compose.yml yet / Phase 7's job" framing since this now *is* the production Dockerfile).
  - Added `packages.lock.json` to the build-stage `COPY` and switched `dotnet restore` to `--locked-mode` for reproducible image builds (the original `Dockerfile.dotnet` restored without the lock file present, which would silently regenerate it instead of enforcing it).
  - **Verified**: `docker build -f Dockerfile -t bio-queue-monitor:dotnet-cutover-check .` succeeds end to end; test tag removed afterward (`docker rmi`).
- **`docker-compose.yml`**: zero structural changes needed — `build: .` already points at the (now-.NET) root `Dockerfile`, `ports: ["8080:8080"]`, `depends_on: postgres: condition: service_healthy`, `env_file: .env`, and logging config all carry over unchanged, confirming DEV-003's earlier finding that .NET listens on the same port/env-var contract. Updated one comment that referenced the Python source path (`app/poller/poll_service.py`) to point at the .NET equivalent (`src/BioQueueMonitor/Polling/PollAdvisoryLock.cs`) — the advisory-lock documentation text itself is still accurate and was left intact.
  - **Verified**: `docker compose -f docker-compose.yml config` (with a temporary `.env` copied from `.env.example`, deleted immediately after) renders valid Compose YAML with all expected env vars, ports, and service topology.
- **`docker-compose.dev.yml`** / **`docker-compose.test.yml`**: read both — confirmed zero Python references (grepped for `python|pip|uvicorn|fastapi|venv`, no hits) and no app-image references at all (Postgres/RabbitMQ infra only). Left untouched as expected.
- **`.env.example`**: read fully — grepped for Python-specific terms, no hits. All var names already match what the .NET `SettingsOptions` binder expects (confirmed via the `docker compose config` env dump). Left untouched.

## Task 3 — Documentation

- **`docs/system-architecture.md`** — full rewrite from the as-built `src/BioQueueMonitor/**` tree (walked the actual file listing, not memory): module table now lists real namespaces/files (`Alerts/`, `Configuration/`, `Data/Repositories/`, `RabbitMq/`, `Rules/`, `Web/Api/`, `Pages/`, `Workers/`), data-flow narrative updated to reference `PollWorker`/`RuleEngine`/`AlertStateMachine`/`DispatcherWorker`, deployment section describes the promoted Dockerfile, added a "Test infrastructure" section and a "Migration history" section linking both plans. 135 lines (well under the 800-line convention).
- **`docs/code-standards.md`** — full rewrite: C# naming (PascalCase files/types, internal-by-default visibility), `TreatWarningsAsErrors`/`dotnet format` quality gates, Dapper/no-ORM stance (mirrors Python's asyncpg/no-ORM decision), `TimeProvider` injection pattern, xUnit v3 naming without underscores, `ImmutableArray`/`ImmutableDictionary` convention on records, locked restore via `packages.lock.json`. 48 lines.
- **`docs/deployment-guide.md`** — targeted edits, not a rewrite (structure/checklists/backup/rollback/TLS guidance were already generic and accurate): updated the header, prerequisites line (SDK requirement, "no Python toolchain"), the pre-deployment validation command block (`dotnet build`/`dotnet test` instead of `pytest`), and added a new "Build & run" section with `dotnet run`, `dotnet test`, and `docker build`/`docker compose up` commands. 276 lines.
- **`docs/development-roadmap.md`** — appended a new top section describing the .NET rewrite and linking the rewrite plan + deviation ledger; retitled the old phase table "(Python/FastAPI — superseded)" without deleting any of its content.
- **`docs/project-changelog.md`** — added a new `[Unreleased] — .NET 10 parity rewrite` entry (Changed/Deviations/Docs) above the existing `[v0.1.0]` entry, which is now labeled "Python/FastAPI implementation (superseded, retained for history)"; fixed a duplicate `**Status:**` line left over from the edit. All prior content preserved.
- **`README.md`** — updated architecture diagram labels (FastAPI→.NET/ASP.NET Core, Jinja2→Razor Pages), added a one-line stack summary, replaced the Python venv/uvicorn quickstart with `dotnet run --project src/BioQueueMonitor`, replaced the `ruff`/`pytest` dev commands with `dotnet format`/`dotnet build`/`dotnet test`, updated the plan links and the closing Status paragraph. Kept the existing tone/structure (config table, alert semantics, troubleshooting sections untouched — none of that content is Python-specific).

## Verification loop results

1. `dotnet build BioQueueMonitor.slnx -c Release` — **0 Warning(s), 0 Error(s)** (no `.cs`/`.csproj` touched; confirms no regression).
2. `docker build -f Dockerfile -t bio-queue-monitor:dotnet-cutover-check .` — **succeeded**; test tag removed via `docker rmi` afterward.
3. `.github/workflows/ci.yml` — validated with `rhysd/actionlint` (via Docker) — **exit 0, no findings**.
4. `docker compose -f docker-compose.yml config` — **valid Compose YAML**, all env vars/ports/topology as expected (used a temporary `.env` copied from `.env.example` since the file requires one to exist at all; deleted immediately after the check, never committed).

## Files changed

- Modified: `.github/workflows/ci.yml`, `Dockerfile` (content replaced), `docker-compose.yml`, `README.md`, `docs/system-architecture.md`, `docs/code-standards.md`, `docs/deployment-guide.md`, `docs/development-roadmap.md`, `docs/project-changelog.md`
- Renamed/deleted: `Dockerfile.dotnet` → merged into root `Dockerfile` (git recognizes as a rename)
- Untouched (verified, no changes needed): `docker-compose.dev.yml`, `docker-compose.test.yml`, `.env.example`

No `git commit` was run, per instructions.

## Unresolved questions

- None found. `.env.example` and both non-production compose files needed literally zero content changes (only a source-path comment in `docker-compose.yml` was updated) — DEV-003's earlier parity finding held up under direct inspection.
- The CI image-scan step uses `aquasecurity/trivy-action@0.29.0`; this pins a specific action version but not a Trivy vulnerability-DB snapshot, so scan results can vary run-to-run as new CVEs are published against base-image packages. This is normal/expected for a vuln scanner and not something to pin further without a stated policy — flagging only so the coordinating session is aware if a future CI run fails on a newly-disclosed CVE in the `aspnet:10.0` base image rather than a real regression.

**Status:** DONE

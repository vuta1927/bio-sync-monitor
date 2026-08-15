# Phase 6 — Docker Image + DB Compatibility Validation Report

Scope: Phase 6's two remaining requirements — "Image test: non-root, health, graceful
stop, startup migration ordering" and "Compatibility: Python-created DB -> .NET
start/read/write/restart; rollback read-only smoke." This is a pre-cutover validation
gate only. No production Dockerfile/compose swap — that's Phase 7.

New artifact: `Dockerfile.dotnet` (repo root). Not referenced by `docker-compose.yml`
or CI; the root `Dockerfile` (Python) is untouched and remains the deployed image
until Phase 7. `.dockerignore` got two additive lines (`**/bin/`, `**/obj/`) so the
build context doesn't ship local dotnet build output; nothing existing was removed.

## Image build

- Base tags: build stage `mcr.microsoft.com/dotnet/sdk:10.0.203` (pinned to the exact
  patch in `global.json`), final stage `mcr.microsoft.com/dotnet/aspnet:10.0`.
- **Found + fixed during build**: the floating `sdk:10.0` tag currently resolves to
  SDK `10.0.400`. `global.json` pins `10.0.203` with `rollForward: latestPatch`, which
  only rolls within the same feature band (the hundreds digit — `2xx` vs `4xx`), so
  the floating tag fails `dotnet restore` with "Requested SDK version: 10.0.203 ...
  not found". Switched to the exact tag `mcr.microsoft.com/dotnet/sdk:10.0.203`
  (confirmed to exist via `docker manifest inspect`). This is a Dockerfile-only fix,
  no `global.json`/production code touched.
- Multi-stage: SDK stage restores via `packages.lock.json` (`dotnet restore
  src/BioQueueMonitor/BioQueueMonitor.csproj`) then `dotnet publish -c Release
  --no-restore`; final stage copies only `/app/publish`, no SDK/compiler present.
- Embedded migrations: `Data/Migrations/*.sql` are `EmbeddedResource` in the csproj —
  publish output has no loose `.sql` files (confirmed via `docker history`, no
  migrations dir layer), and the container applied all 5 successfully at runtime (see
  below), so embedding-through-publish works as expected.
- Result: **372MB**, **21 layers** (`docker images` / `docker history`).
- `curl` (~6.5MB) added to the final stage — required because `/healthz` always
  returns HTTP 200 with `{"status":"ok"|"degraded", ...}` in the body (see
  `src/BioQueueMonitor/Web/Api/HealthEndpoints.cs`); a body-blind `curl -f` would
  report "healthy" even with the DB down. `HEALTHCHECK` greps the body for
  `"status":"ok"`.
- `EXPOSE 8080` + `ASPNETCORE_URLS=http://+:8080` — no compose/env change needed when
  Phase 7 swaps images (matches `docker-compose.yml`'s `"8080:8080"` mapping as-is).

## Task 2 — image inspection

### Non-root user

```
$ docker exec phase6-app whoami
app
$ docker exec phase6-app id
uid=1654(app) gid=1654(app) groups=1654(app)
```
Confirmed non-root. Used the aspnet base image's built-in `app` user via `USER
$APP_UID` rather than `useradd` — the base image already ships one on the `10.0` tag
(UID/GID 1654), so no custom user creation was needed (unlike the Python image, whose
`python:3.12-slim` base has no built-in equivalent).

### Health transitions (both branches)

**Healthy** (fresh empty Postgres, reachable):
```
$ docker inspect --format='{{.State.Health.Status}}' phase6-app
healthy
$ docker inspect --format='{{json .State.Health.Log}}' phase6-app
[{"Start":"...09:54:13...","End":"...09:54:13...","ExitCode":0,"Output":""},
 {"Start":"...09:54:43...","End":"...09:54:43...","ExitCode":0,"Output":""}]
```

**Unhealthy** (`DATABASE_URL` host = `nonexistent-host`, unresolvable):
```
$ docker inspect --format='ExitCode={{.State.ExitCode}} Status={{.State.Status}}' phase6-app-unhealthy
ExitCode=139 Status=exited
$ docker inspect --format='{{.State.Health.Status}}' phase6-app-unhealthy
unhealthy
```

**Finding (not fixed, flagged for triage)**: `MigrationStartupService.StartAsync`
(`src/BioQueueMonitor/Data/MigrationStartupService.cs`) does not catch DB-connect
failures. When Postgres is unreachable *at startup*, `MigrationRunner.RunAsync` throws
an unhandled `NpgsqlException`, which propagates out of `IHostedService.StartAsync`
and crashes the whole host before Kestrel ever binds — the container never serves
`/healthz` at all (connection refused, not a 200/"degraded" response), and exits with
code 139 (SIGSEGV) rather than a clean non-zero code. Net effect on the container
health check is still correct (curl fails → `unhealthy`), so this doesn't block the
gate, but it means "DB down at boot" produces a crash-loop rather than the
graceful/degraded startup a reader of `HealthEndpoints.cs`'s doc comment ("must never
500, even before the DB pool is ready") might expect — that guarantee only covers the
*ongoing* health check once the app is up, not the migration-gated startup path. This
is very likely intentional (schema must exist before anything can run) and probably
mirrors the Python app's own startup behavior, but is flagged for the coordinating
session to confirm parity rather than assumed. Exit code 139 instead of the .NET
default 134 (SIGABRT) for an unhandled-exception fail-fast is itself an artifact of
the containerized crash-report path, not a functional bug.

### Startup migration ordering

Confirmed empirically via container logs — migrations complete strictly before Kestrel
starts listening:
```
info: BioQueueMonitor.Data.MigrationRunner[0]
      Applied migration 001-init-queue-tables.sql
... (002-005) ...
info: BioQueueMonitor.Workers.RetentionWorker[0]
      Retention removed 0 snapshots and 0 stale queue states older than 30 days
...
info: Microsoft.Hosting.Lifetime[14]
      Now listening on: http://[::]:8080
```
`MigrationStartupService` is registered first in `DataRegistrationExtensions`
(`services.AddMonitorData` runs before `AddMonitorWorkers` in `Program.cs`), and
`IHostedService.StartAsync` implementations run in registration order before the
generic host's web-server hosted service starts accepting connections. Verified inside
the real container against a fresh empty Postgres, not just read from source.

On restart against an **already-migrated** DB, no `Applied migration ...` lines
appeared — confirms migrations are not re-run (each is gated by
`schema_migrations`).

### Graceful stop

```
$ time docker stop phase6-app
real    0m0.544s
$ docker inspect --format='ExitCode={{.State.ExitCode}} Status={{.State.Status}} OOMKilled={{.State.OOMKilled}}' phase6-app
ExitCode=0 Status=exited OOMKilled=false
```
Logs end with `info: Microsoft.Hosting.Lifetime[0] / Application is shutting
down...` — SIGTERM handled cleanly, no forced kill (well under the 10s default grace
period), exit code 0, no unhandled exceptions in the shutdown tail.

## Task 3 — DB compatibility / rollback rehearsal

1. **Fresh Postgres, schema applied by the .NET app itself** (byte-identical to
   `app/db/migrations/*.sql` per earlier parity verification, so equivalent to a
   Python-created DB): all 5 migrations applied, `schema_migrations` populated.
2. **Seeded realistic pre-existing data** directly via `psql` to simulate a database a
   previously-running Python instance had been operating against:
   - `app_config`: bumped to `version=7`, `updated_by='python-app-operator'`,
     `updated_at` backdated 2 days, overlay changed (`poll_interval_seconds=45`,
     `rule_no_consumer_for_minutes=15`).
   - `queue_state`: 3 rows across two vhosts (`/`, `reporting`), including one DLQ
     queue.
   - `alerts`: 1 active `firing` alert (`no_consumer:/:orders.process`,
     `notify_count=4`).
3. **Started the .NET container fresh against this pre-populated DB**:
   - No `Applied migration ...` log lines — confirmed no re-migration.
   - No errors/exceptions in startup logs.
   - `GET /healthz` → `{"status":"ok","database":"ok"}`.
   - `GET /api/queues` (Basic-auth) → returned the 3 seeded rows correctly (plus one
     live-polled row from the dev RabbitMQ, expected — the poller was pointed at the
     real dev RabbitMQ management API read-only, harmless).
   - `GET /api/config` → `version=7`, `updated_by="python-app-operator"`,
     `poll_interval_seconds=45`, `rule_no_consumer_for_minutes=15` — all seeded values
     read back correctly through the real config-merge code path.
   - `GET /api/alerts` → the seeded firing alert returned intact
     (`notify_count=4`, `annotations` preserved).
4. **Write path**: `PUT /api/config` with `{"data":{"poll_interval_seconds":50},
   "version":7}` → `200`, response `version=8`, `updated_by="admin"`. Verified
   directly in Postgres (`SELECT version, updated_by, data->>'poll_interval_seconds'
   FROM app_config`) — matches.
5. **Restart** (`docker stop` + `docker start`, same container, same DB volume): no
   re-migration; `/api/config` still shows `version=8`/`poll_interval_seconds=50`;
   `/api/alerts` still shows the firing alert with all fields intact. Rows, config
   version, and the active alert all survived the restart.
6. **Rollback read-only smoke**: after all of the above writes, queried the schema and
   data with a plain `psql` client (not through the app):
   - `\d app_config`, `\d queue_state`, `\d alerts` — column set, types, defaults,
     indexes/constraints all match the 5 migration files exactly; no unexpected
     columns, no type changes.
   - `SELECT version, updated_by FROM app_config` → `8, admin` — cleanly readable.
   - `SELECT count(*) FROM queue_state` → `4` — all rows present.
   - `SELECT state, dedup_key FROM alerts` → `firing, no_consumer:/:orders.process` —
     present, correct.
   - `SELECT version FROM schema_migrations ORDER BY version` → exactly the 5 known
     files, nothing else. No destructive/incompatible schema change was made by the
     .NET app at any point — a hypothetical rollback to the Python app would find the
     same schema it left behind. Verified empirically, not assumed (per the task's
     instruction not to just trust "same migration files ⇒ automatically compatible").

## Cleanup

All test containers (`phase6-app`, `phase6-app-unhealthy`, `phase6-pg`), the test
network (`phase6-dotnet-net`), and the built test image
(`bio-queue-monitor-dotnet:phase6`) were removed. Pre-existing dev containers
`bio-sync-monitor-postgres-1` and `bio-sync-monitor-rabbitmq-1` were left untouched
and healthy throughout (confirmed via `docker ps` before and after). `Dockerfile.dotnet`
and the `.dockerignore` additions remain in the repo as the validated artifacts.

## Bugs found

- **Flagged, not fixed** (behavioral question for the coordinating session, not a
  clear-cut bug): `MigrationStartupService` has no try/catch around
  `MigrationRunner.RunAsync`/`ConfigService.SeedIfAbsentAsync`. A DB outage at
  container boot crashes the whole host (exit 139) instead of the app starting and
  reporting `/healthz` as `"degraded"`. Confirm against Python's startup behavior
  before deciding whether this needs a fix — did not touch
  `src/BioQueueMonitor/**` per the task's scope boundary.
- No other bugs surfaced under real containerized conditions. Migration ordering,
  non-root user, health-check semantics, graceful shutdown, and DB read/write/restart
  compatibility all behaved as required.

## Unresolved questions

- Should `MigrationStartupService` catch startup-time DB-connect failures and let the
  app come up in a degraded state instead of crash-looping? Needs a decision (and, if
  yes, an owner) before Phase 7 — out of this task's scope to fix.

**Status:** DONE_WITH_CONCERNS

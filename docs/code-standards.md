# Code Standards

**Updated:** 2026-08-15 · .NET 10 parity rewrite

## Naming

- **C# files: `PascalCase`**, matching the primary type they contain (e.g. `AlertDispatcher.cs`, `PollAdvisoryLock.cs`). This follows standard .NET convention and intentionally overrides the repo-wide kebab-case preference for source files — decision recorded here; do not relitigate per file.
- Everything else (`.md`, `.sql`, `.yml`): kebab-case, long descriptive names.
- Classes/records/methods/properties: `PascalCase`; local variables/parameters: `camelCase`; env vars: `UPPER_SNAKE` (unchanged from the Python implementation — same names, same values).
- **Internal-by-default visibility.** Types and members are `internal` unless a cross-assembly consumer (a test project via `InternalsVisibleTo`, or ASP.NET's own conventions for `Program`) requires `public`. Minimize public surface area.

## Structure & size

- Every code file < 200 LOC — split by concern before it grows past that (same convention as the Python implementation).
- All config read via `Configuration/SettingsOptions.cs` (env-bound) or `Configuration/ConfigService.cs` (DB-backed runtime config) only; no ad-hoc `Environment.GetEnvironmentVariable` reads elsewhere.
- Comments state constraints/intent, not narration of the next line.

## Quality gates

- `dotnet format BioQueueMonitor.slnx --verify-no-changes` clean.
- `dotnet build BioQueueMonitor.slnx -c Release` — **0 warnings, 0 errors** (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended` in `Directory.Build.props`; a regression here fails CI).
- `dotnet test` (unit + integration/E2E) green before commit; never skip/disable tests to pass.
- Secrets never logged — `RuntimeConfig` is structurally secret-free (no `SecretStr`-equivalent fields); tests assert masking in dashboard/API responses.

## Database & API

- **No ORM.** Dapper + `NpgsqlDataSource`; raw SQL with numbered parameters (`$1`, `$2`, ... via Npgsql's positional parameter syntax). Gives full control over query plans and prevents N+1 surprises — mirrors the Python project's "no ORM, asyncpg + raw SQL" stance.
- **No destructive Mgmt API calls in production code.** `RabbitMqManagementClient` is GET-only. RabbitMQ declares/deletes queues only in integration tests against throwaway test queues/vhosts (`Testcontainers.RabbitMq`).
- **Parameterized SQL only.** No string interpolation in query construction; all user input bound via parameters.
- **Minimal API route groups** for JSON endpoints (`Web/Api/*Endpoints.cs`); **Razor Pages** for the server-rendered dashboard (`Pages/*.cshtml`). No Blazor, no EF Core, no SPA — deliberately out of scope per the rewrite plan.

## Testing & Time

- **Injectable `TimeProvider` for time-dependent logic.** `AlertDispatcher`, `AlertStateMachine`, `RateLimiter`, and other time-dependent types take `TimeProvider` via constructor DI (`TimeProvider.System` in production, `Microsoft.Extensions.Time.Testing.FakeTimeProvider` in tests — deterministic time advancement, no sleeps).
- **xUnit v3** with the Microsoft.Testing.Platform runner (`global.json` → `test.runner`). Test method names use `PascalCase` without underscores (e.g. `HealthEndpointIsPublicAndHealthy`, not `health_endpoint_is_public_and_healthy` or `Health_Endpoint_Is_Public_And_Healthy`).
- **Immutable value types on records.** `ImmutableArray<T>`/`ImmutableDictionary<TKey,TValue>` are used on record types holding collections (rule params, override sets) instead of mutable `List<T>`/`Dictionary<TKey,TValue>`, so record equality and defensive copying behave correctly.
- **Config round-trip tested.** Contract fixture tests ensure missing keys ⇒ env defaults, unknown keys ⇒ ignored (forward/backward compat across versions) — same guarantee the Python implementation provided.

## Security & Architecture

- **Secrets never in `RuntimeConfig`.** The DB-backed runtime config model has no secret fields by design; password/token fields live in `SettingsOptions` (env-only) only. DB backups are therefore lower-classification than `.env`.
- **One matching implementation shared.** Queue filtering logic (`RabbitMq/QueueSelector.cs`) is reused by both the poller (`Polling/PollCoordinator.cs`) and the Config-screen preview endpoint (`Web/Api/ConfigPreviewEndpoints.cs`). Never duplicate pattern matching.
- **Locked restore.** `RestorePackagesWithLockFile=true` in `Directory.Build.props`; `packages.lock.json` is committed per project and CI restores with `--locked-mode` so dependency versions are reproducible and any drift fails the build loudly.

## Git

- Conventional commits (`feat:`, `fix:`, `refactor:`, `test:`); no AI references.
- Never commit `.env` or real credentials; `.env.example` carries placeholders only.

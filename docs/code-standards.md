# Code Standards

**Updated:** 2026-08-14

## Naming

- **Python files: `snake_case`** (modules must be importable identifiers). This intentionally overrides the repo-wide kebab-case preference — decision recorded here; do not relitigate per file.
- Everything else (`.md`, `.sql`, `.yml`, `.html`): kebab-case, long descriptive names.
- Functions/vars: `snake_case`; classes: `PascalCase`; env vars: `UPPER_SNAKE`.

## Structure & size

- Every code file < 200 LOC — split by concern before it grows past that.
- All config read via `app.config.Settings` only; no `os.environ` reads elsewhere.
- Comments state constraints/intent, not narration of the next line.

## Quality gates

- `ruff check .` clean (rules: E, F, I, UP, B; line length 100).
- `pytest` green before commit; never skip/disable tests to pass.
- Secrets never logged — pass config dumps through `logging_setup.redact()`; tests assert masking.

## Database & API

- **No ORM.** asyncpg only; raw SQL with numbered parameters (`$1`, `$2`, ...). Gives full control over query plans and prevents N+1 surprises.
- **No destructive Mgmt API calls in production code.** Poller only reads (`GET /api/queues`). RabbitMQ declares/deletes queues only in integration tests against throwaway test queues.
- **Parameterized SQL only.** No string interpolation or f-strings in query construction; all user input bound via parameters.

## Testing & Time

- **Injectable clock for time-dependent logic.** `dispatcher.py`, `state_machine.py` accept a `clock: Callable[[], float]` for testing (fake clock advances deterministically, no sleeps). Same pattern in all time-dependent modules.
- **Config round-trip tested.** `test_config_version_compat` ensures missing keys ⇒ env defaults, unknown keys ⇒ ignored (forward/backward compat across versions).

## Security & Architecture

- **Secrets never in RuntimeConfig.** `RuntimeConfig` model has no `SecretStr` fields by design; password/token fields live in `Settings` (env-only) only. DB backups are therefore lower-classification than `.env`.
- **One matching implementation shared.** Queue filtering logic (`queue_filter.select()`) reused by both poller (`poll_service.py`) and Config-screen preview endpoint (`routes_config.py`). Never duplicate pattern matching.

## Git

- Conventional commits (`feat:`, `fix:`, `refactor:`, `test:`); no AI references.
- Never commit `.env` or real credentials; `.env.example` carries placeholders only.

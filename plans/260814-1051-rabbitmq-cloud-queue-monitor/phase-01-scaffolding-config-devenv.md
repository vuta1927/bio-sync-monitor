# Phase 01 — Scaffolding, Config, Dev Environment

## Context Links

- Overview: [plan.md](./plan.md)
- Research (background; cross-site parts obsolete): `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md`
- Rules: `.claude/rules/development-rules.md`, `.claude/rules/documentation-management.md`

## Overview

- **Priority:** P1 (blocks everything)
- **Status:** Pending
- **Effort:** 3h
- Create repo skeleton, dependency manifest, typed config layer, structured logging, health endpoint, local dev stack (Postgres + RabbitMQ containers). No business logic yet.

## Key Insights

- Repo is EMPTY and **not a git repo** — `git init` required first.
- Python modules must be importable ⇒ **snake_case** for `.py` (global RULES.md: "snake_case for Python"). Kebab-case for `.md`/`.sql`/`.yml`/`.html`.
- Config surface is large (~35 env vars). Centralize in one `Settings` object; every later phase reads config only from there (DRY). CSV-glob fields parsed once into lists.
- A local RabbitMQ container is mandatory dev infra — the poller cannot be developed or tested against prod.

## Requirements

**Functional**
- `python -m app` / `uvicorn app.main:app` boots, serves `GET /healthz` → `{status, version, uptime_s}`.
- All config from env vars, with `.env` support for local dev and documented defaults.
- Invalid/missing required config ⇒ fail fast at startup with a clear message (not a 500 later).
- `docker compose -f docker-compose.dev.yml up` gives Postgres 16 + RabbitMQ 3.13-management on localhost.

**Non-functional**
- Every file <200 LOC.
- Secrets never logged (redact password fields in config dump).
- Logging: structured key=value or JSON line, UTC timestamps, level from `LOG_LEVEL`.

## Architecture

```
env / .env ─► Settings (pydantic-settings, validated once)
                 │
                 ├─► logging_setup(level)
                 └─► FastAPI app (lifespan: startup validates, shutdown cancels tasks)
                        └─ GET /healthz
```

Lifespan pattern is the extension point: phase 2 attaches the DB pool + poll task to the same lifespan.

## Related Code Files

**Create**
- `pyproject.toml` — deps, ruff + pytest config
- `.env.example` — every env var with a safe default + comment
- `.gitignore`, `.dockerignore`
- `README.md` — what it is, quickstart, config table (stub; expanded phase 6)
- `app/__init__.py` — `__version__`
- `app/main.py` — app factory + lifespan + `/healthz`
- `app/config.py` — `Settings`, `get_settings()` cached
- `app/logging_setup.py` — logger config, secret redaction
- `docker-compose.dev.yml` — postgres + rabbitmq (management) for local dev
- `docs/project-overview-pdr.md`, `docs/system-architecture.md` — seeded from plan.md (short)
- `tests/__init__.py`, `tests/test_config.py`, `tests/test_health_endpoint.py`

**Modify / Delete:** none (greenfield).

## Implementation Steps

1. `git init`; create `main` branch; add `.gitignore` (`.venv`, `__pycache__`, `.env`, `*.pyc`, `data/`).
2. `pyproject.toml`: `requires-python = ">=3.12"`. Runtime deps: `fastapi`, `uvicorn[standard]`, `httpx`, `asyncpg`, `pydantic-settings`, `jinja2`. Dev: `pytest`, `pytest-asyncio`, `ruff`. Ruff: line-length 100, select `E,F,I,UP,B`.
3. `app/config.py` — `Settings(BaseSettings)` with `env_file=".env"`, fields grouped by domain:
   - app: `app_env`, `log_level`, `http_port=8080`, `display_timezone="Asia/Ho_Chi_Minh"`
   - db: `database_url` (required)
   - rabbitmq: `rabbitmq_mgmt_url` (required), `rabbitmq_user`, `rabbitmq_password` (required), `rabbitmq_vhosts=""` (csv; empty ⇒ all), `rabbitmq_verify_tls=True`, `poll_interval_seconds=30`, `poll_timeout_seconds=10`
   - filters: `queue_include_patterns="*"`, `queue_exclude_patterns="amq.*"`, `dlq_patterns="*.dlq,*-dlq,*.dead-letter"`
   - rules: `rule_no_consumer_enabled=True`, `rule_no_consumer_for_minutes=10`, `rule_no_consumer_min_ready=1`, `rule_dlq_enabled=True`, `scrape_fail_alert_after=3`
   - alerting: `alert_batch_window_seconds=60`, `alert_repeat_interval_minutes=240`, `alert_resolve_grace_cycles=1`, `alert_send_resolved=True`
   - telegram: `telegram_enabled=False`, `telegram_bot_token=""`, `telegram_chat_id=""`, `telegram_max_msg_per_min=18`
   - smtp: `smtp_enabled=False`, `smtp_host/port/user/password/from/to/starttls`
   - dashboard: `dashboard_auth_enabled=True`, `dashboard_user="admin"`, `dashboard_password=""`
   - retention: `snapshot_retention_days=30`, `event_retention_days=180`
   Add `@property` csv→`list[str]` parsers (`vhost_list`, `include_globs`, `exclude_globs`, `dlq_globs`). Validators: `poll_interval_seconds >= 10`; if `telegram_enabled` then token+chat required; if `dashboard_auth_enabled` then password non-empty; `rabbitmq_mgmt_url` must be http(s) and have no trailing slash (strip it).
4. `app/logging_setup.py` — `configure_logging(level)`; `redact(mapping)` masking any key matching `password|token|secret` → `***`. Log the redacted effective config once at startup.
5. `app/main.py` — `create_app()`; `lifespan` = async contextmanager (startup: configure logging, load settings, log redacted config; shutdown: nothing yet). `GET /healthz` returns version + uptime. Module-level `app = create_app()`.
6. `docker-compose.dev.yml` — `postgres:16-alpine` (POSTGRES_DB=bioqueue, port 5432, named volume), `rabbitmq:3.13-management-alpine` (ports 5672/15672, default guest/guest).
7. `.env.example` mirroring every setting with comments + local-dev values pointing at the compose services.
8. Seed `docs/project-overview-pdr.md` (problem, scope, non-goals) and `docs/system-architecture.md` (diagram from plan.md). Keep short; phase 6 finalizes.
9. Tests: `test_config.py` (defaults, csv parsing, validators reject bad values, missing required raises), `test_health_endpoint.py` (TestClient 200 + shape).
10. Run `ruff check .` and `pytest` — both clean. Commit `feat: project scaffolding and configuration`.

## Todo List

- [ ] git init + `.gitignore` / `.dockerignore`
- [ ] `pyproject.toml` with deps + ruff/pytest config
- [ ] `app/config.py` Settings + parsers + validators
- [ ] `app/logging_setup.py` with secret redaction
- [ ] `app/main.py` app factory, lifespan, `/healthz`
- [ ] `docker-compose.dev.yml` (postgres + rabbitmq-management)
- [ ] `.env.example` documenting all vars
- [ ] `README.md` stub + `docs/` seeds
- [ ] Unit tests for config + health
- [ ] `ruff check .` + `pytest` green

## Success Criteria

- `uvicorn app.main:app` starts; `curl localhost:8080/healthz` → 200 JSON.
- Removing `DATABASE_URL` ⇒ startup aborts with named-field error (not a stack trace at request time).
- Startup log shows config with password/token masked — verified by test asserting `"***"` and absence of raw secret.
- `docker compose -f docker-compose.dev.yml up -d` → RabbitMQ UI reachable at `localhost:15672`.
- `ruff check .` exit 0; `pytest` all pass; no file >200 LOC.

## Risk Assessment

| Risk | L×I | Mitigation |
|---|---|---|
| Kebab-case rule misapplied to `.py` ⇒ unimportable modules | Med×High | Decision recorded here + in `docs/code-standards.md`: snake_case for `.py`, kebab-case elsewhere |
| Config sprawl becomes unreadable | Med×Med | Group fields by domain + comment blocks; `.env.example` is the single source of truth for docs |
| Windows dev / Linux deploy divergence (paths, line endings) | Med×Med | Docker for all runtime; `.gitattributes` `* text=auto eol=lf`; no OS-specific paths in code |
| Secret leak into logs | Low×High | Redaction helper + test asserting masking |

**Rollback:** revert the phase commit; nothing external is created except dev containers (`docker compose down -v`).

## Security Considerations

- `.env` gitignored; only `.env.example` committed (placeholder values, never real creds).
- RabbitMQ creds must belong to a read-only `monitoring`-tagged user — documented in `.env.example`, enforced in phase 6 docs.
- Dashboard password required when auth enabled (validator) so it cannot ship open by accident.
- No secrets in `docs/`.

## Next Steps

- Blocks: phase 02 (needs `Settings` + lifespan hook).
- Follow-up: confirm real vhost/queue/DLQ naming (unresolved Q1) to set `dlq_patterns` defaults before deploy.

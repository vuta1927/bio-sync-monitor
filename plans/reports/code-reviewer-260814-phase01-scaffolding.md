# Code Review — commit 76be116 (Phase 1 scaffolding)

Scope: app/config.py, app/logging_setup.py, app/main.py, tests/, pyproject.toml, docker-compose.dev.yml, .env.example
Plan: plans/260814-1051-rabbitmq-cloud-queue-monitor/phase-01-scaffolding-config-devenv.md
14/14 tests pass, ruff clean. Findings below verified empirically where marked [verified].

## Critical

### C1. DB password leaks into startup log via `database_url` [verified]
`main.py:21` logs `redact(settings.model_dump())`. `redact()` masks by key regex `password|token|secret` — key `database_url` doesn't match, so full DSN incl. embedded password (`postgresql://user:REALDBPASS@db:5432/bioqueue`) printed plaintext at every startup. Ran it: `"REALDBPASS" in redacted output == True`.
Existing test can't catch this: `test_startup_log_masks_secrets` uses DSN password `p` (single char, trivially present in any output).
**Fix**: in `redact()`, also scrub URL userinfo in string values (e.g. `re.sub(r"://([^:/@]+):[^@]+@", r"://\1:***@", value)`), or make `database_url` a `SecretStr`/`PostgresDsn` handled explicitly. Add test asserting a distinctive DSN password is masked.

### C2. Invalid config at startup dumps ALL secrets into traceback [verified]
`model_validator(mode="after")` failure (e.g. `telegram_enabled=true` with empty token) raises pydantic `ValidationError` whose message embeds `input_value={...entire settings dict...}` — includes `rabbitmq_password`, `dashboard_password`, DSN. Verified: `DASHSECRET` visible in the error string. In prod this ValidationError escapes `lifespan` → uvicorn prints it on failed startup → secrets in logs/CI output precisely when ops is debugging config.
Note: this fires BEFORE `configure_logging()` runs, so no redaction layer even theoretically applies.
**Fix** (either/both):
- Use `SecretStr` for `rabbitmq_password`, `telegram_bot_token`, `smtp_password`, `dashboard_password` — pydantic then renders `SecretStr('**********')` in `input_value` and in `repr()`. `database_url` still needs C1 handling.
- Catch `ValidationError` at the load boundary, log `e.errors(include_input=False, include_url=False)`, re-raise clean.

### C3. `repr(Settings)` leaks all secrets [verified]
Plain `str` fields → any accidental `logger.info("cfg: %s", settings)` or debugger/traceback local-var dump prints plaintext passwords. `SecretStr` (C2 fix) closes this class of leak structurally; keep `redact()` as second layer for the model_dump path.

## High

### H1. `/healthz` 500s when lifespan hasn't run
`main.py:32` reads `app.state.started_at`, set only in lifespan. `TestClient(create_app()).get(...)` without `with` → `AttributeError` → 500. Current tests use `with`, fine — but phase 2 attaches DB pool + poller to `app.state` the same way, and any route touching pool before/without startup will crash the same way. Cheap guard now: `getattr(app.state, "started_at", None)` and report `"starting"`, or set `started_at` in `create_app()`. At minimum keep the invariant documented.

### H2. `get_settings()` lru_cache + module-level `app = create_app()` — phase-2 test friction
Process-global cache already forces `get_settings.cache_clear()` in tests, and `_client()` never clears AFTER the test — cached test settings persist into later test modules (order-dependent pollution once phase 2 adds settings-driven DB pool / poller intervals). Options: autouse fixture clearing cache in teardown; or `create_app(settings: Settings | None = None)` injection so tests bypass cache entirely (cleaner for phase 2 — poller/pool get settings from app.state, one construction point). Module-level `app = create_app()` is fine for uvicorn target but means importing `app.main` builds an app — keep side effects at import zero (currently true; preserve when adding phase 2 wiring).

### H3. `poll_timeout_seconds` unvalidated vs interval
Phase 2 poll loop: `poll_timeout_seconds >= poll_interval_seconds` (or <= 0) → overlapping/zombie polls or immediate-fail loop. Add: `> 0` and `< poll_interval_seconds` cross-field check now, while the config file is the deliverable.

## Medium

- **M1. Missing positive-int floors**: `scrape_fail_alert_after`, `alert_repeat_interval_minutes`, `telegram_max_msg_per_min`, `alert_batch_window_seconds`, retention days, `rule_no_consumer_for_minutes` — 0/negative values will produce div-by-zero, alert storms, or delete-everything retention in later phases. One-liner via `Field(ge=1)`.
- **M2. `log_level` unvalidated**: `root.setLevel("VERBOSE")` → `ValueError` deep in logging at startup with unhelpful trace. Validate against `{DEBUG,INFO,WARNING,ERROR,CRITICAL}` in Settings for a clean fail-fast message.
- **M3. `display_timezone` unvalidated**: bad TZ blows up at first render (phase 4) instead of startup. `zoneinfo.ZoneInfo(value)` in a validator.
- **M4. `database_url` scheme unvalidated**: asyncpg (phase 2) needs `postgresql://`; typo'd `postgres+asyncpg://` etc. should fail at config, not at pool creation. Mirrors the `rabbitmq_mgmt_url` validator you already have.
- **M5. compose ports bind 0.0.0.0**: `"5432:5432"` / `"15672:15672"` expose dev Postgres (weak creds) + RabbitMQ guest UI to the LAN on the Windows host. Use `"127.0.0.1:5432:5432"` form. Dev-only but zero-cost fix.

## Low

- L1. `redact()` is shallow (top-level keys only). Fine for flat Settings; will silently stop covering nested dumps. Comment the constraint or recurse.
- L2. `configure_logging()` runs inside lifespan → repeated `TestClient` startups re-clear root handlers (why caplog breaks, correctly noted in test comment); pre-startup uvicorn boot lines use default format. Acceptable; alt: configure in `create_app()`/module entry.
- L3. `test_missing_required_fails_fast` deletes only 3 env vars; passes today because `match="database_url"` is substring — but if only `DASHBOARD_PASSWORD` present in env the dashboard rule error could shadow expectations. Delete all 4.
- L4. `pytest-asyncio` + `asyncio_mode=auto` declared, no async tests yet — fine, phase 2 will use.
- L5. `.env.example` `RABBITMQ_USER=guest` fine for dev (guest is loopback-only in RabbitMQ anyway); "monitoring tag" comment is good guidance.

## Positive

- Fail-fast required fields, `_env_file=None` test isolation, init-kwarg overrides beat env — test harness is sound.
- `capsys`-over-`caplog` rationale comment in test_health_endpoint.py — exactly the kind of comment that prevents a future "fix" regression.
- Monotonic clock for uptime; mgmt URL normalization (trailing slash + scheme check); cross-field enable→requires validators; `extra="ignore"` avoids env-noise crashes.
- Empty-secret stays visible as empty in `redact()` — deliberate, tested; helps ops distinguish unset vs masked.

## Recommended actions (priority order)

1. C1+C3: `SecretStr` for the 4 secret fields; scrub URL userinfo in `redact()`; add DSN-leak regression test with distinctive password.
2. C2: sanitize `ValidationError` at load boundary (`errors(include_input=False)`).
3. H3+M1+M2: tighten validators (`Field(ge=1)`, timeout<interval, log_level enum).
4. H1: `getattr` guard on `started_at`.
5. H2: settings injection or autouse cache-clear fixture before phase 2 lands.
6. M5: loopback-bind compose ports.

## Metrics

- Tests: 14/14 pass. Ruff: clean. Type hints present throughout; no mypy configured (fine for phase 1).

## Unresolved questions

- Phase 2: will DSN come from `DATABASE_URL` verbatim into asyncpg, or split fields? Affects whether `SecretStr` DSN or userinfo-scrub is the right C1 fix.
- Is dashboard basic-auth (phase 4?) the reason `dashboard_password` has no min length? If exposed beyond localhost, add length floor then.

**Status:** DONE_WITH_CONCERNS
**Summary:** Scaffolding solid; but two verified secret-leak paths (DB password in "redacted" startup log; full secrets dump in ValidationError on bad config at startup) must be fixed before phase 2 builds on this config/logging layer.
**Concerns/Blockers:** C1/C2/C3 are correctness-of-security issues, not style — recommend fixing before phase 2 starts. No blockers.

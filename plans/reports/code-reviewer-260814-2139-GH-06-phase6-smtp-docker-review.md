# Phase 6 Review — SMTP, Tests, Deployment, Docs

Scope: uncommitted diff + new untracked files for phase 6 (SMTP channel, dispatcher
concurrency fix, Docker packaging, integration/e2e/security tests, CI, docs). Pytest
run (219 passed) already verified by requester; this review targets what tests can't
catch: correctness, security, CI mechanics, doc accuracy.

## Critical

### 1. CI "unit" job will fail — `pytest_configure` unconditionally connects to Postgres at collection time
`tests/conftest.py` imports `pytest_configure` from `tests/integration/conftest.py`:
```python
from tests.integration.conftest import (
    db_pool, env_test_settings, pytest_configure, rabbitmq_client, rabbitmq_http_client,
)
```
Because `pytest_configure` is a pytest hook, importing it into the root conftest's
module namespace makes pluggy pick it up as a hook on **every** pytest invocation,
regardless of `-m` marker selection — hook registration happens before test
collection/filtering. The hook body unconditionally opens an `asyncpg` pool against
`127.0.0.1:15432` and runs migrations, with no guard/env check.

`.github/workflows/ci.yml`'s `unit` job runs `pytest -m "not integration and not e2e" -v`
with **no** postgres/rabbitmq services defined (only the `integration` job has them).
Reproduced locally with no docker containers running:
```
$ python -m pytest -m "not integration and not e2e" --collect-only -q
INTERNALERROR> ... ConnectionRefusedError: [WinError 1225] ...
```
Collection itself crashes with an `INTERNALERROR` before any unit test runs. This
will break every PR/push to `main`/`dev` at the `unit` job, contradicting the plan's
own success criterion ("CI green: ... all unit + integration + e2e pass"). The
requester's local 219-passed run didn't surface this because it ran with
docker-compose.test.yml's Postgres already up on 15432 the whole time — the failure
only appears when the unit-only marker subset runs in isolation, i.e. exactly what
CI's `unit` job does.

Fix direction: don't import `pytest_configure` into the root conftest (rename it /
scope it to `tests/integration/conftest.py` only, which pytest already auto-discovers
as a conftest in that subtree), or guard it behind an env var / `session.config.getoption`
check so it's a no-op when no integration/e2e tests are selected.

## High

### 2. Dispatcher's per-channel `touch_notified` fix has zero test coverage for the multi-channel case
Phase 06's Key Insight explicitly calls out the bug: Telegram succeeding while SMTP
fails in the same flush must not silently suppress SMTP's own retry. The fix in
`app/alerts/dispatcher.py` (`asyncio.gather(..., return_exceptions=True)`,
`touch_notified` fires once if ≥1 channel succeeds) reads correctly by inspection —
but no test anywhere (unit, integration, or e2e) constructs a dispatcher with **two**
channels and asserts the documented behavior. Confirmed via search:
- `tests/test_dispatcher_batching.py` — every test builds `channels={"telegram": channel}`, single channel only.
- `tests/e2e/conftest.py` — `e2e_dispatcher` wires `channels={"fake_channel": e2e_fake_channel}`, also single channel.
- No test file references two channel names together (`grep` for `"telegram".*"smtp"` across `tests/` returns nothing).

Success Criteria explicitly promises: "one channel failing ⇒ the other still
delivers, two `alert_notifications` rows with differing status" — this is untested.
Given this is the specific regression this phase was meant to close, it should have
its own unit test (two fake channels, one raising, assert both get a notification
row with differing status and `touch_notified` is called exactly once with the
full alert_ids list).

## Medium

### 3. `smtp_channel.py` has no unit tests
`app/alerts/channels/telegram_channel.py` has a dedicated `tests/test_telegram_channel.py`.
`app/alerts/channels/smtp_channel.py` has no equivalent — `_resolve_recipients`,
`_build_message`, `_html_escape`, and the `ChannelSendError` exception-mapping branch
(`aiosmtplib.SMTPException | OSError | TimeoutError`) are pure/unit-testable logic
with zero direct coverage. (Only indirectly exercised via the security tests'
config-response assertions, which don't call `.send()`.)

## Low

### 4. SMTP subject line doesn't match spec
Phase spec (Implementation Steps #1): `subject "[bio-queue-monitor] {kind}: {n} alert(s)"`.
Actual: `SUBJECT = "[bio-queue-monitor] alert notification"` (static, `app/alerts/channels/smtp_channel.py:19`) —
kind/count info only lives in the body, not the subject. Minor triage-from-inbox
regression versus spec, not a functional bug.

### 5. `docs/deployment-guide.md` pre-deployment SMTP test command is not valid
Line 125: `python -m smtplib -h ${SMTP_HOST} -p ${SMTP_PORT} -u ${SMTP_USER} -p ${SMTP_PASSWORD}`.
`smtplib` has no CLI entry point with these flags (and `-p` is duplicated for two
different meanings). An operator following this literally gets an error, not a
connectivity test. Everything else spot-checked in `deployment-guide.md` and
`README.md`'s config table (env vs DB-editable split, monitoring-user permissions,
`RABBITMQ_MGMT_URL`/`SMTP_*` names) matches `app/config/settings.py` /
`app/config/runtime_model.py` field names correctly.

### 6. `docker-compose.yml`'s `deploy.replicas: 1` is inert outside Swarm mode
`deploy:` keys (including `replicas`) are only enforced by `docker stack deploy` /
Swarm; plain `docker compose up` ignores them, and `docker compose up --scale
bio-queue-monitor=2` would still start two containers despite this key. The comment
in the file correctly identifies the advisory lock as "the guard, not a load
balancer" so the actual safety net is real, but the `deploy.replicas: 1` line itself
provides no enforcement in the documented deployment path (plain compose, not
Swarm) — worth a one-line comment adjustment so a future reader doesn't believe this
line is what prevents a second instance.

### 7. CI's `integration` job doesn't use `docker-compose.test.yml`
Plan step 9 specifies "integration (compose services + pytest -m integration)".
The actual `ci.yml` uses GitHub Actions' native `services:` block (functionally
equivalent — GH Actions blocks job steps until healthchecks pass, so there's no
missing wait/readiness gate, and teardown is automatic). `docker-compose.test.yml`
is therefore only exercised for local dev runs, not CI. Not a bug, but confirm this
is the intended design (two parallel definitions of the same test infra to keep in
sync) rather than an oversight.

## Verified correct (no issues found)
- Dispatcher concurrency fix: channels sent via `asyncio.gather(return_exceptions=True)`,
  one `alert_notifications` row per channel via `_send_one`, `touch_notified` called
  once iff `any_success` — matches the phase spec's required semantics.
- No secret leakage: `RuntimeConfig` has no `smtp_password`/secret fields (structural,
  `model_config = ConfigDict(extra="ignore")`); Config screen template only renders
  `secrets_status.smtp_password.hint`; `app/main.py` reads the real password only via
  `settings.smtp_password.get_secret_value()` at channel construction, never logged
  (verified no `self._password` reference outside the constructor).
- `docker-compose.yml`'s advisory-lock comment matches the actual implementation in
  `app/poller/poll_service.py` (`pg_try_advisory_lock`, fixed lock id, released on
  shutdown/connection loss).
- All `/api/config/*` write endpoints (including `test-message`) sit behind
  `Depends(require_auth)` at the router level; security tests assert 401/403 for
  unauthenticated writes.
- `.dockerignore` / `Dockerfile` correctly exclude test/docs/plan directories and
  build tools from the final image; non-root user, healthcheck present.

## Unresolved Questions
- Is `docker-compose.test.yml` intended to stay CI-unused (local-only), or should
  `ci.yml`'s `integration` job actually shell out to it for parity? If kept as-is,
  worth a one-line comment in `docker-compose.test.yml` saying "local dev only, CI
  uses native GH Actions services" so the divergence reads as intentional.

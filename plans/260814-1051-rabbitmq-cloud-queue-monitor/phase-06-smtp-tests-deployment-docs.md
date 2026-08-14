# Phase 06 — SMTP Channel, Integration/E2E Tests, Docker Deployment, Docs

## Context Links

- Overview: [plan.md](./plan.md) | Prev: [phase-05](./phase-05-dashboard-and-reports.md)
- Rules: `.claude/rules/development-rules.md`, `.claude/rules/documentation-management.md`

## Overview

- **Priority:** P2 (P1 for the deployment part)
- **Status:** Code/tests/docs done; actual cloud deploy + 24h observation NOT done (no cloud host access from this session — operator action, see docs/deployment-guide.md)
- **Effort:** 6h
- Second alert channel (SMTP) incl. enabling its Config-screen card, the integration/e2e layer that unit tests cannot cover, production Docker packaging, and the docs set required by `documentation-management.md`.

## Key Insights

- SMTP is a drop-in `AlertChannel` if phase 04's interface held — if it does not fit, that is a design bug in phase 04, not a reason to special-case here.
- Unit tests already cover rule/state-machine branches. What is still unverified is the **wiring**: migrations on a real Postgres, real Management API response shapes, the full poll→rule→alert→send chain. That is exactly what integration/e2e must target — do not re-test pure functions.
- E2E must use a **fake channel/local SMTP sink**, never the real Telegram API or a real mail relay (flaky, rate-limited, spammy).
- Time-dependent behaviour (`for`, repeat, batch window) must be driven by an **injectable clock**, not `sleep(600)` in tests.
- Single-instance deployment is a design constraint (advisory lock is the guard, not a load balancer): `deploy.replicas` must stay 1 and the docs must say why.
- **SMTP splits across both config tiers**: host/port/from/recipients are DB-editable; the password is env-only. The Config screen's SMTP card just stops being disabled — no new config plumbing if phases 02/05 held.
- **Runtime config changes the upgrade story**: `app_config` survives redeploys, so a new image must tolerate an older config row (unknown keys ignored, missing keys fall back to env defaults). That is a forward/backward-compat contract worth an explicit test, not an assumption.
- **Docs must state which settings are env vs UI** — otherwise operators will edit `.env`, restart, and wonder why the DB value still wins.
- **Known gap from phase 04 review**: `dispatcher._flush_batch` computes `touch_notified` ids as a union across *all* channels, not per-channel — with only Telegram wired this was inert. Once SMTP exists, Telegram succeeding while SMTP fails in the same flush would still advance `last_notified_at`, silently suppressing SMTP's own retry until the next repeat interval. Decide here: either give `alerts` a per-channel notified marker, or accept "notified via any channel resets the repeat timer for all channels" as the documented behavior — do not let it stay an unexamined assumption.

## Requirements

**Functional**
- SMTP channel: plaintext + simple HTML body, STARTTLS optional, configurable from/to (multiple recipients), enabled independently of Telegram.
- Both channels receive the same batch; failure of one must not block the other.
- SMTP card on the Config screen becomes editable (host, port, from, recipients, enable toggle, "send test") with the password shown masked as env-only.
- Config forward/backward compatibility: a config row written by an older version loads on a newer one (missing keys ⇒ env defaults) and unknown keys from a newer version are ignored, not fatal.
- `docker compose up -d` on the deploy host runs the service (+ Postgres if not external), with healthcheck, restart policy, log rotation.
- Migrations run automatically on container start.
- Docs: `README.md`, `docs/project-overview-pdr.md`, `docs/system-architecture.md`, `docs/code-standards.md`, `docs/deployment-guide.md`, `docs/development-roadmap.md`, `docs/project-changelog.md`.

**Non-functional**
- Full test suite (unit + integration) runs in CI <3 min.
- Image built on `python:3.12-slim`, non-root user, no build toolchain in the final layer.
- Container memory <256MB steady state at 500 queues.

## Test Matrix

| Level | Target | Tooling | Gate |
|---|---|---|---|
| Unit | config model/service, queue_filter, sample mapping, dlq delta branches, override resolver, state machine transitions, batching, rate limiter, formatter, report SQL helpers | pytest + fake clock + `MockTransport` | 100% branch coverage on `app/rules/` and `app/alerts/state_machine.py` |
| Integration | migrations idempotency, repos against real Postgres, mgmt client against real RabbitMQ (queues created by the test), advisory lock blocks 2nd instance, config seed→save→reload round-trip, old/new config-row compatibility | pytest + docker-compose.test.yml | all pass, no test skips |
| E2E | publish→no consumer→`for` elapsed (clock injected)→fake channel receives 1 batched message; DLQ publish→event row + alert; RabbitMQ stopped→scrape alert + no false resolves; restart→no duplicate notify; **config change via `PUT /api/config` alters the next cycle's behaviour without restart**; **queue removed from patterns ⇒ silent resolve, no message**; **per-queue override lowers `for` and fires early** | pytest + real Postgres + real RabbitMQ + `FakeChannel` | all pass |
| Security | no secret in any config response / rendered page / log line; write endpoints reject unauthenticated calls | pytest | all pass |
| Manual (pre-prod) | real Telegram bot + real SMTP relay against staging RabbitMQ; dashboard smoke over HTTPS incl. Config save → observed effect | checklist in `docs/deployment-guide.md` | signed off before prod cutover |

## Architecture (deployment)

```
host (Linux, docker)
 ├─ reverse proxy (nginx/caddy, TLS) ──► bio-queue-monitor:8080  [replicas: 1]
 ├─ bio-queue-monitor container  ──HTTPS──► Cloud RabbitMQ :15672 (monitoring user)
 │        │                      ──HTTPS──► api.telegram.org
 │        │                      ──SMTP───► relay
 │        └──► postgres:5432 (container w/ named volume, or external managed PG)
 └─ nightly `pg_dump` cron → backup dir  (documented, not automated by this service)
```

## Related Code Files

**Create**
- `app/alerts/channels/smtp_channel.py` — `aiosmtplib`, STARTTLS, multi-recipient
- `Dockerfile` — multi-stage, non-root
- `docker-compose.yml` — production stack (service + optional postgres)
- `docker-compose.test.yml` — postgres + rabbitmq for CI
- `.github/workflows/ci.yml` — ruff + pytest (unit) + pytest (integration w/ services)
- `tests/integration/conftest.py` — DB/Rabbit fixtures, migration bootstrap, cleanup
- `tests/integration/test_migrations.py`, `test_repositories.py`, `test_mgmt_client_live.py`, `test_advisory_lock.py`, `test_config_roundtrip.py`, `test_config_version_compat.py`
- `tests/e2e/test_stuck_queue_alert_flow.py`, `tests/e2e/test_dlq_alert_flow.py`, `tests/e2e/test_scrape_failure_flow.py`, `tests/e2e/test_runtime_config_change_flow.py`
- `tests/fakes/fake_channel.py`, `tests/fakes/fake_clock.py`
- `docs/deployment-guide.md`, `docs/code-standards.md`, `docs/development-roadmap.md`, `docs/project-changelog.md`

**Modify**
- `app/main.py` — register SMTP channel when enabled.
- `README.md` — full quickstart, config table, screenshots-free ops guide.
- `docs/project-overview-pdr.md`, `docs/system-architecture.md` — finalize from as-built.

## Implementation Steps

1. **`smtp_channel.py`** — implements `AlertChannel` (incl. `target_overrides` for test sends); `aiosmtplib.send()` with timeout 15s; host/port/from/recipients from `EffectiveConfig`, password from env `Settings`; subject `[bio-queue-monitor] {kind}: {n} alert(s)`; body = the same rendered text (plus a minimal `<pre>` HTML alternative); raises `ChannelSendError` on failure so the dispatcher's retry/persistence path is reused unchanged.
2. **Enable the SMTP card** in `config.html` (remove the disabled state), register the channel in `test_sender` so "send test" works for email, and confirm no new endpoints were needed — if any are, phases 02/05 leaked an abstraction and that is the bug to fix.
3. **Dispatcher hardening** — send to channels concurrently with `asyncio.gather(..., return_exceptions=True)`; persist one `alert_notifications` row per channel; `touch_notified` only if ≥1 channel succeeded.
4. **`Dockerfile`** — stage 1 installs deps into a venv; stage 2 `python:3.12-slim`, copy venv + `app/`, `USER app`, `EXPOSE 8080`, `HEALTHCHECK CMD python -c "urllib..."` on `/healthz`, `CMD uvicorn app.main:app --host 0.0.0.0 --port 8080`.
5. **`docker-compose.yml`** — service with `env_file`, `restart: unless-stopped`, `deploy.replicas: 1` + comment explaining the advisory lock, `logging` json-file `max-size:10m max-file:3`, `depends_on: postgres (service_healthy)`; postgres with named volume + healthcheck. Commented block for using an external managed Postgres instead.
6. **`docker-compose.test.yml`** — postgres + `rabbitmq:3.13-management-alpine` with healthchecks; used by CI and local integration runs.
7. **Integration tests** — fixtures spin migrations on a scratch DB per session; `test_mgmt_client_live` declares queues (`itest.q`, `itest.q.dlq`) via the Management API, publishes via HTTP `/api/exchanges/.../publish` (test-only usage; production code never publishes), asserts parsing; `test_advisory_lock` starts two poll services and asserts only one polls; `test_config_roundtrip` seeds → saves via service → reloads and asserts the poller sees the new values; `test_config_version_compat` loads a row missing new keys (⇒ env defaults) and a row with unknown extra keys (⇒ ignored, no error).
8. **E2E tests** — full app wiring with `FakeChannel` + `FakeClock`:
   - stuck queue: publish 5, no consumer, advance clock past `for` ⇒ exactly 1 batched message, `alerts.state='firing'`.
   - DLQ: publish 2 to `itest.q.dlq` ⇒ 1 `dlq_events` row (delta 2) + 1 message; publish 1 more ⇒ `event_total=3`, still 1 message total.
   - scrape failure: point client at a dead port ⇒ after N cycles `monitor_scrape_failed` fires and existing alerts are NOT resolved.
   - restart: rebuild app objects from the same DB ⇒ no duplicate notification.
   - runtime config: `PUT /api/config` lowering `for_minutes` ⇒ next cycle fires earlier; removing a queue from include patterns ⇒ its firing alert resolves with **zero** messages; adding a disable-override ⇒ conditions stop.
9. **CI workflow** — jobs: `lint` (ruff), `unit` (pytest -m "not integration"), `integration` (compose services + pytest -m integration). Fail the build on any failure; **no `continue-on-error`, no skipped tests**.
10. **Docs**
   - `README.md`: what/why, architecture diagram, quickstart (dev + prod), **config table split into "env-only (secrets + bootstrap)" vs "editable in the UI"**, alert semantics (`for` / repeat / batch), troubleshooting (401 from Mgmt API, no Telegram messages, advisory lock warning, "I edited .env but nothing changed" → DB value wins, reset with `DELETE FROM app_config`).
   - `docs/deployment-guide.md`: prerequisites, monitoring-user creation (`rabbitmqctl add_user` + `set_user_tags ... monitoring` + read-only permissions), TLS/reverse proxy, backup (`pg_dump` cron — now also protects the config row), upgrade procedure (pull image → compose up → migrations auto-apply → config row preserved), rollback (previous image tag; forward-only schema; config compatible both ways), pre-prod manual checklist incl. a Config save round-trip.
   - `docs/code-standards.md`: snake_case for `.py` / kebab-case elsewhere, <200 LOC/file, no ORM, parameterized SQL only, no destructive Mgmt API calls, injectable clock for time logic, **secrets never in `RuntimeConfig`**, **one matching implementation shared by poller and preview**.
   - `docs/system-architecture.md`: as-built components, data flow, table schemas, config resolution order, failure modes table.
   - `docs/development-roadmap.md` + `docs/project-changelog.md`: phases 1–6 status, v0.1.0 entry (note the Config screen scope addition and the approved mockup).
11. Tag `v0.1.0`; deploy to the cloud host; run the manual checklist; watch for 24h before declaring done.

## Todo List

- [x] `smtp_channel.py` + concurrent multi-channel dispatch
- [x] Enable SMTP card on the Config screen + register in `test_sender`
- [x] `Dockerfile` (multi-stage, non-root, healthcheck)
- [x] `docker-compose.yml` (prod) + `docker-compose.test.yml` (CI)
- [x] Integration fixtures + tests (migrations, repos, live mgmt client, advisory lock, config round-trip + version compat)
- [x] E2E flows (stuck queue, DLQ, scrape failure, restart, runtime config change)
- [x] `FakeChannel` + `FakeClock`
- [x] CI workflow: lint + unit + integration, zero skips
- [x] README + 6 docs files, incl. env-vs-UI config table
- [ ] Manual pre-prod checklist executed (real Telegram + SMTP + Config save round-trip) — **operator action, not done**
- [ ] Tag v0.1.0, deploy, 24h observation — **operator action, not done (no cloud host access this session)**

## Success Criteria

- SMTP enabled ⇒ the same batch arrives by email; Telegram disabled ⇒ email still sent (and vice versa); one channel failing ⇒ the other still delivers, two `alert_notifications` rows with differing status.
- `docker compose up -d` on a clean host ⇒ healthy container, migrations applied, first poll succeeds within 60s.
- Container restart ⇒ no duplicate notifications, no false DLQ events (verified in the 24h window).
- CI green: ruff clean, all unit + integration + e2e pass, no skipped tests, runtime <3 min.
- Branch coverage on `app/rules/` and `app/alerts/state_machine.py` = 100%.
- `docs/` contains all 7 files, each reflecting as-built (not aspirational) behaviour.
- Steady-state container memory <256MB; CPU negligible between polls.
- Fresh operator can go from clone to running service using README alone.
- SMTP host/recipients editable from the Config screen; password stays masked env-only; "send test" delivers an email.
- Upgrade to a new image with an existing `app_config` row ⇒ settings preserved, service healthy, no manual migration.
- Rolling back to the previous image with a newer config row ⇒ unknown keys ignored, service healthy.
- `DELETE FROM app_config` then restart ⇒ row re-seeded from env (documented reset path works).

## Risk Assessment

| Risk | L×I | Mitigation |
|---|---|---|
| Integration tests flaky in CI (Rabbit slow to start) | High×Med | Compose healthchecks + explicit readiness wait in fixtures; retries on connect, not on assertions |
| Temptation to skip failing tests to ship | Med×High | CI has no `continue-on-error`; project rule: never skip tests to pass a build |
| Two instances accidentally deployed ⇒ double alerts | Med×High | `replicas: 1` + advisory lock + startup warning log; documented in deployment guide |
| Postgres volume lost ⇒ alert/event history gone | Low×High | Named volume + documented `pg_dump` cron; service self-heals state on restart (baseline re-established, no false events) |
| SMTP relay blocks/quarantines burst mail | Med×Med | Same batch window applies; recipient list configurable; failure recorded and retried |
| Docs drift from code | High×Low | Docs written from as-built in this phase; changelog updated per release |
| Forward-only migrations ⇒ awkward downgrade | Low×Med | Pre-production greenfield; documented: roll back image, schema stays (additive-only rule) |
| Config row incompatible across versions ⇒ boot failure | Med×High | Missing keys ⇒ env defaults, unknown keys ignored; both directions covered by `test_config_version_compat`; corrupt row ⇒ env fallback (phase 02) |
| Operator edits `.env` and expects a change ⇒ confusion | High×Low | README troubleshooting entry + UI copy stating DB wins; documented reset via `DELETE FROM app_config` |
| Losing the Postgres volume now also loses tuned config | Low×Med | `pg_dump` cron covers `app_config` + `queue_rule_overrides`; env defaults keep the service functional meanwhile |

**Rollback:** redeploy the previous image tag; schema is additive-only so an older image tolerates newer tables, and the config row is compatible both directions. Channel-level rollback: toggle Telegram/SMTP from the Config screen (no redeploy, no restart).

## Security Considerations

- Container runs as non-root, read-only app dir; no secrets baked into the image (all via `env_file` with `chmod 600` on the host).
- SMTP credentials + bot token + DB password only in the host `.env`; never in git, never in logs, never in `alert_notifications`.
- TLS terminated by the reverse proxy; dashboard never exposed on plain HTTP publicly.
- RabbitMQ monitoring user: `monitoring` tag, read-only permissions (`configure=^$`, `write=^$`, `read=.*`) — exact commands in the deployment guide.
- CI must not receive production secrets; integration tests use throwaway containers only.
- Egress allow-list documented: RabbitMQ mgmt host, `api.telegram.org`, SMTP relay, Postgres.
- `app_config` contains no secrets by construction — DB backups can be handled at a lower classification than `.env`; state this in the deployment guide so backups are not over- or under-protected.
- Dashboard write endpoints (config save, overrides, test sends) require auth and are audited; the deployment guide must require a strong `DASHBOARD_PASSWORD` and TLS before exposing the Config screen.

## Next Steps

- Post-v0.1.0 backlog (only if requested): per-queue drilldown charts, CSV export, message-rate/consumer-lag rules, alert silences/maintenance windows, retention tuning based on observed volume.
- Feed real-world tuning back into `docs/development-roadmap.md` after the 24h observation.

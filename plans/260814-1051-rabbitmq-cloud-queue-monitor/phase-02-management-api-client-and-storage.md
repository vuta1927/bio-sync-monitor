# Phase 02 — Management API Client, DB Schema, Poll Loop, Runtime Config Service

## Context Links

- Overview: [plan.md](./plan.md) | Prev: [phase-01](./phase-01-scaffolding-config-devenv.md)
- Research: `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md` §1 (Mgmt API), §Common Pitfalls
- Design source of truth: `./visuals/dashboard-mockups.html` → Config screen (fields this phase must be able to store)
- Docs: https://www.rabbitmq.com/docs/management (HTTP API), https://www.rabbitmq.com/docs/monitoring

## Overview

- **Priority:** P1
- **Status:** Pending
- **Effort:** 7.5h
- Poll `/api/queues/{vhost}` on an interval, filter queues, persist a time-series snapshot row per queue and upsert a durable "current state" row. Plus: the **runtime config service** (env defaults ⊕ DB overlay) that every later phase reads from. This phase produces data only — no rules, no alerts.

## Key Insights

- **vhost must be URL-encoded**: default vhost `/` → `%2F`. Naive f-string breaks on day one.
- **`columns=` param** trims the response massively (default per-queue payload is huge). Request only needed fields.
- **Pagination changes the response shape**: with `page`/`page_size` the API returns `{items:[...], page, page_count, ...}`; without, a bare JSON list. Client must handle both.
- **`message_stats` may be absent** on a queue with no traffic since node start — never assume the key exists.
- **`queue_state` must be persisted, not in-memory.** A restart with in-memory-only previous values would either re-fire a DLQ event for old messages or silently miss one.
- Poll duration can exceed the interval on a slow/large cluster ⇒ need single-flight; and a second service instance would double everything ⇒ Postgres advisory lock.
- `/api/overview` is the cheapest connectivity/health probe (also yields `rabbitmq_version`, `cluster_name`). Reused verbatim by the Config screen's "test connection" button in phase 05.
- **Config must be resolved once per cycle, not read ad-hoc.** If different components re-read config mid-cycle they can disagree (e.g. poller uses old patterns, rules use new ones). One `EffectiveConfig` snapshot is taken at the top of the cycle and threaded through.
- **Secrets never enter the DB overlay.** The overlay model must not even have fields for them — that is the enforcement, not a code review convention.
- **Config service must degrade, not crash.** DB unreachable at boot ⇒ serve env defaults and log loudly; the monitor working with stale/default config beats a monitor that will not start.

## Requirements

**Functional**
- Every `poll_interval_seconds` (**from effective config**): fetch queues for configured vhosts (empty ⇒ all vhosts via `/api/queues`), apply include/exclude globs, flag DLQs by glob, write `queue_snapshots` rows + upsert `queue_state`.
- Track per queue: `messages`, `messages_ready`, `messages_unacknowledged`, `consumers`, publish/deliver/ack rates, cumulative `message_stats.publish`.
- Poll cycle records outcome (ok / failed + error) for later use by the scrape-failure rule.
- Migrations applied automatically at startup, idempotent, versioned.
- Retention job deletes `queue_snapshots` older than `snapshot_retention_days` (once/day).
- **Config service:** on first boot seed `app_config` from env defaults; thereafter `EffectiveConfig = env defaults ⊕ DB overlay` (DB wins), reloaded at the top of each poll cycle and on demand after a UI save. Exposes `get()`, `reload()`, `save(overlay, updated_by, expected_version)`.
- **`queue_rule_overrides` table** created and readable (consumed in phase 03, edited in phase 05).
- Auto-discovery toggle: `auto_discover=true` ⇒ glob matching over all queues; `false` ⇒ only queues whose exact names are listed in `include_patterns` (no globbing).

**Non-functional**
- One poll cycle for 500 queues completes <5s; single HTTP request per vhost page.
- Poll failures never crash the process; exponential-ish backoff capped at the interval.
- All timestamps `timestamptz`, generated in UTC.

## Architecture

```
config_service:  Settings(env, incl. SECRETS) ─┐
                                               ├─► EffectiveConfig (frozen, versioned)
                 app_config.data (JSONB, DB) ──┘        ▲ secrets present ONLY from env side
                                                        │ reload() at top of each cycle
poll_service.run_forever()                              │
  └ every cfg.poll_interval_seconds, holding pg_advisory_lock(BIO_QUEUE_LOCK_ID):
      cfg = await config_service.reload()  ──────────────┘
      mgmt_client.list_queues(vhost)  ──httpx AsyncClient (basic auth, keep-alive)
        │  handles: %2F encoding, columns=, pagination, both response shapes
        ▼
      queue_filter.select(raw)  ──► [QueueSample(vhost,name,messages,ready,unacked,
        │                              consumers,rates,publish_total,is_dlq)]
        ▼
      snapshot_repo.insert_batch(samples)      → queue_snapshots (append-only history)
      state_repo.load_previous() / upsert()    → queue_state    (last value per queue, durable)
        ▼
      PollResult(ok=True, cfg, samples=[...], previous={key: PrevState})  ──► (phase 03 consumes)
```

`PollResult` is the seam: phase 03 subscribes to it; phase 02 just logs it. `cfg` rides along so rules/alerting never re-read config themselves.

## Related Code Files

**Create**
- `app/db/pool.py` — asyncpg pool create/close, `acquire()` helper
- `app/db/migrate.py` — runner: `schema_migrations(version, applied_at)`, applies `NNN-*.sql` in order inside a transaction
- `app/db/migrations/001-init-queue-tables.sql`
- `app/db/migrations/002-runtime-config.sql` — `app_config` + `queue_rule_overrides` (DLQ events migration renumbers to 003 in phase 03)
- `app/config/runtime_model.py` — `RuntimeConfig` pydantic model (non-secret fields only) + `EffectiveConfig` (runtime ⊕ secrets, frozen)
- `app/config/config_service.py` — seed / load / merge / save with optimistic `version`
- `app/db/repositories/config_repo.py` — `load()`, `seed_if_absent()`, `save(data, version, updated_by)`
- `app/db/repositories/override_repo.py` — `list_all()`, `upsert()`, `delete()`
- `app/db/repositories/snapshot_repo.py` — `insert_batch`, `delete_older_than`
- `app/db/repositories/queue_state_repo.py` — `load_all`, `upsert_batch`, `delete_absent_since`
- `app/rabbitmq/mgmt_client.py` — `RabbitMgmtClient`: `overview()`, `list_vhosts()`, `list_queues(vhost|None)`
- `app/rabbitmq/queue_sample.py` — `QueueSample` dataclass + `from_api(dict)` mapper (defensive `.get`)
- `app/rabbitmq/queue_filter.py` — glob include/exclude/dlq matching (`fnmatch.fnmatchcase`)
- `app/poller/poll_service.py` — interval loop, advisory lock, single-flight, error handling, `PollResult`
- `app/poller/retention_service.py` — daily cleanup task
- `tests/test_queue_filter.py`, `tests/test_queue_sample_mapping.py`, `tests/test_mgmt_client.py` (httpx `MockTransport`), `tests/test_poll_service.py`, `tests/test_config_service.py`

**Modify**
- `app/main.py` — lifespan: create pool → run migrations → seed/load config → start poll + retention tasks → cancel on shutdown; `/healthz` gains `db_ok`, `last_poll_at`, `last_poll_ok`, `config_version`.
- `app/config.py` — no new keys; env values now act as **seed defaults** for the overlay (document in the docstring).

## Implementation Steps

1. **Migration `001-init-queue-tables.sql`:**
   ```sql
   CREATE TABLE IF NOT EXISTS schema_migrations (version text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());

   CREATE TABLE queue_snapshots (
     id            bigserial PRIMARY KEY,
     ts            timestamptz NOT NULL,
     vhost         text NOT NULL,
     queue         text NOT NULL,
     messages      bigint NOT NULL,
     messages_ready bigint NOT NULL,
     messages_unacked bigint NOT NULL,
     consumers     int  NOT NULL,
     publish_rate  double precision NOT NULL DEFAULT 0,
     deliver_rate  double precision NOT NULL DEFAULT 0,
     ack_rate      double precision NOT NULL DEFAULT 0,
     is_dlq        boolean NOT NULL DEFAULT false
   );
   CREATE INDEX ON queue_snapshots (vhost, queue, ts DESC);
   CREATE INDEX ON queue_snapshots (ts);

   CREATE TABLE queue_state (
     vhost text NOT NULL, queue text NOT NULL,
     last_ts timestamptz NOT NULL,
     messages bigint NOT NULL, messages_ready bigint NOT NULL,
     messages_unacked bigint NOT NULL, consumers int NOT NULL,
     publish_total bigint,          -- NULL when message_stats absent
     is_dlq boolean NOT NULL DEFAULT false,
     PRIMARY KEY (vhost, queue)
   );

   CREATE TABLE poll_runs (
     id bigserial PRIMARY KEY, ts timestamptz NOT NULL,
     ok boolean NOT NULL, duration_ms int NOT NULL,
     queue_count int NOT NULL DEFAULT 0, error text
   );
   CREATE INDEX ON poll_runs (ts DESC);
   ```
2. **Migration `002-runtime-config.sql`:**
   ```sql
   CREATE TABLE app_config (
     id smallint PRIMARY KEY DEFAULT 1 CHECK (id = 1),   -- single row, enforced
     data jsonb NOT NULL,
     version int NOT NULL DEFAULT 1,
     updated_at timestamptz NOT NULL DEFAULT now(),
     updated_by text NOT NULL DEFAULT 'seed'
   );

   CREATE TABLE queue_rule_overrides (
     id bigserial PRIMARY KEY,
     vhost text,                 -- NULL = any vhost
     queue_pattern text NOT NULL,-- glob, e.g. 'etc.transaction.sync' or 'ops.*'
     rule text,                  -- NULL = all rules
     alerts_enabled boolean NOT NULL DEFAULT true,
     params jsonb NOT NULL DEFAULT '{}'::jsonb,   -- e.g. {"for_minutes": 2}
     note text,
     updated_at timestamptz NOT NULL DEFAULT now(),
     updated_by text
   );
   CREATE INDEX ON queue_rule_overrides (queue_pattern);
   ```
   Precedence when several overrides match: most specific first = exact name > longest pattern > rule-specific > all-rules. Deterministic ordering implemented in phase 03 and unit-tested there.
3. **`app/config/runtime_model.py`** — `RuntimeConfig` (pydantic, non-secret ONLY): `vhosts`, `poll_interval_seconds`, `auto_discover`, `include_patterns`, `exclude_patterns`, `dlq_patterns`, `rule_no_consumer_{enabled,min_ready,for_minutes}`, `rule_dlq_{enabled,min_delta}`, `rule_scrape_fail_{enabled,after}`, `rule_high_backlog_{enabled,threshold,for_minutes}`, `alert_batch_window_seconds`, `alert_repeat_interval_minutes`, `alert_send_resolved`, `dlq_resolve_after_minutes`, `telegram_enabled`, `telegram_chat_id`, `smtp_enabled`, `smtp_host`, `smtp_port`, `smtp_from`, `smtp_recipients`. Same validators as phase 01 (interval ≥10s, ≥1 include pattern, etc.) so UI saves and env boots are validated by identical code (DRY). `EffectiveConfig = RuntimeConfig + secrets pulled from `Settings` at access time; secrets are **not fields of `RuntimeConfig`** — structural enforcement of the two-tier rule.
4. **`app/config/config_service.py`** — `seed_if_absent()` (INSERT ... ON CONFLICT DO NOTHING with env-derived defaults); `reload()` → load row, `RuntimeConfig.model_validate(data)`, on validation error log + fall back to env defaults (never crash the loop); `save(overlay, updated_by, expected_version)` → validate, `UPDATE ... WHERE version = expected_version RETURNING version+1`, 0 rows ⇒ raise `ConfigConflict` (409 in phase 05); on success bump cache and log a diff of changed keys. DB unreachable at boot ⇒ env-defaults mode + `WARNING`.
5. **`app/db/pool.py`** — `create_pool(dsn, min_size=1, max_size=5)`; store on `app.state`. asyncpg only (no ORM).
6. **`app/db/migrate.py`** — read `migrations/*.sql` sorted; for each version not in `schema_migrations`: execute file + insert version, one transaction each. Log applied versions. Idempotent on re-run.
7. **`app/rabbitmq/mgmt_client.py`**
   - Construct `httpx.AsyncClient(base_url, auth=BasicAuth(u,p), timeout=poll_timeout_seconds, verify=verify_tls, headers={"accept":"application/json"})`, reused across polls (connection pooling).
   - `COLUMNS = "name,vhost,messages,messages_ready,messages_unacknowledged,consumers,message_stats.publish,message_stats.publish_details.rate,message_stats.deliver_get_details.rate,message_stats.ack_details.rate"`
   - `list_queues(vhost)` → path `/api/queues` or `/api/queues/{quote(vhost, safe='')}`; params `columns=COLUMNS, page=n, page_size=500`; loop pages until `page >= page_count`; accept both list and `{items:[...]}` shapes.
   - Raise typed `MgmtApiError` on non-2xx (include status + short body); map 401 → explicit "check credentials/monitoring tag" message.
8. **`app/rabbitmq/queue_sample.py`** — dataclass + `from_api`: nested `message_stats` accessed defensively; `publish_total = stats.get("publish")` (may be `None`); rates default `0.0`.
9. **`app/rabbitmq/queue_filter.py`** — `select(samples, cfg)`: if `auto_discover` ⇒ keep when any include glob matches AND no exclude glob matches; if not ⇒ keep only exact-name membership in `include_patterns`. Set `is_dlq` when any dlq glob matches. Case-sensitive `fnmatchcase`. Pure function; also returns `excluded_count` so phase 05's "matched queues preview" reuses it (DRY — the preview must not reimplement matching).
10. **`app/poller/poll_service.py`**
   - `async def run_forever()`: `while not stopped:` → `cfg = await config_service.reload()` → `try: await self.poll_once(cfg)` `except Exception: log.exception` → `await asyncio.sleep(cfg.poll_interval_seconds)` (interval re-read each cycle ⇒ UI changes apply without restart).
   - Single-flight: the loop awaits each cycle; additionally guard with `asyncio.Lock` for manual-trigger endpoint (phase 5 "poll now").
   - Advisory lock: at loop start `SELECT pg_try_advisory_lock($1)` with a fixed key; if not acquired, log warning "another instance owns polling" and idle-retry every 30s. Release on shutdown.
   - `poll_once()`: resolve vhost list (config or `list_vhosts()`), fetch, filter, `previous = state_repo.load_all()`, insert snapshots, upsert state, insert `poll_runs` row, return `PollResult`.
   - Expose `last_result` for `/healthz` + phase 03/05.
11. **`app/poller/retention_service.py`** — daily task: `snapshot_repo.delete_older_than(days)`, `queue_state_repo.delete_absent_since(days)` (rows whose `last_ts` older than retention ⇒ queue deleted upstream). Log counts.
12. **Wire into `app/main.py` lifespan**; ensure tasks are cancelled and awaited on shutdown (no "Task was destroyed" warnings).
13. **Tests** — `MockTransport` fixtures covering: bare-list response, paginated response, missing `message_stats`, `%2F` vhost path assertion, 401 error mapping; filter truth table incl. `auto_discover=false` exact-match mode; `poll_once` with fake repos asserting snapshot+state writes and `poll_runs` on failure. Config service: seed-on-first-boot, DB overlay wins over env, secrets absent from `RuntimeConfig` fields (introspection assert), invalid stored JSON ⇒ env fallback not crash, version conflict ⇒ `ConfigConflict`, interval change picked up next cycle.
14. Manual verify against dev RabbitMQ: create queues `demo`, `demo.dlq`, publish messages, confirm rows in Postgres via `psql`; `UPDATE app_config SET data = jsonb_set(...)` then confirm the next cycle uses the new interval/patterns without restart.

## Todo List

- [ ] `001-init-queue-tables.sql` + `migrate.py` runner
- [ ] `002-runtime-config.sql` (`app_config` single-row + `queue_rule_overrides`)
- [ ] `db/pool.py` + lifespan wiring
- [ ] `config/runtime_model.py` (non-secret fields only) + `config/config_service.py` (seed/merge/save/version)
- [ ] `config_repo.py` + `override_repo.py`
- [ ] `mgmt_client.py` (encoding, columns, pagination, both shapes, typed errors)
- [ ] `queue_sample.py` defensive mapper
- [ ] `queue_filter.py` pure filter (glob + exact mode, returns excluded_count)
- [ ] `snapshot_repo.py` + `queue_state_repo.py`
- [ ] `poll_service.py` (loop, config reload per cycle, advisory lock, single-flight, poll_runs)
- [ ] `retention_service.py` daily cleanup
- [ ] `/healthz` extended with db + last poll + config_version
- [ ] Unit tests (MockTransport + fake repos + config service) green
- [ ] Manual verification against dev RabbitMQ via psql, incl. live config change

## Success Criteria

- With dev RabbitMQ running: `queue_snapshots` gains one row per selected queue per interval; `SELECT count(*) FROM queue_snapshots` grows monotonically.
- `queue_state` holds exactly one row per selected queue with `last_ts` advancing.
- Default vhost `/` queues are polled successfully (proves `%2F` encoding).
- Stopping RabbitMQ ⇒ process stays alive, `poll_runs.ok=false` rows with error text, `/healthz` shows `last_poll_ok=false`.
- Starting a second instance ⇒ it logs "another instance owns polling" and writes no snapshots.
- Payload check: `columns=` in use — response size per poll noticeably smaller than an unfiltered call (spot-check in logs).
- First boot on an empty DB ⇒ exactly one `app_config` row seeded from env, `version=1`.
- Changing `poll_interval_seconds` / patterns directly in `app_config` ⇒ takes effect on the next cycle, **no restart**, and the change is logged as a key diff.
- `RuntimeConfig.model_fields` contains **no** password/token/secret field (asserted by test — the two-tier boundary is structural).
- Corrupt `app_config.data` ⇒ service keeps polling on env defaults and logs an error (does not crash-loop).

## Risk Assessment

| Risk | L×I | Mitigation |
|---|---|---|
| vhost `/` not encoded ⇒ 404 on every poll | High×High | `quote(vhost, safe='')`; explicit unit test asserting `%2F` in request path |
| Response shape differs paginated vs not | High×Med | Client normalizes both; tests for both |
| `message_stats` missing ⇒ KeyError kills the loop | High×High | Defensive mapper + test; `publish_total` nullable in DB |
| Poll slower than interval ⇒ overlapping cycles | Med×Med | Awaited sequential loop + `asyncio.Lock`; log warning when duration > interval |
| Two instances ⇒ duplicate data/alerts | Med×High | Postgres advisory lock; documented single-instance deploy |
| Snapshot table unbounded growth | Med×Med | Retention job + index on `ts`; 500 queues × 2880 polls/day ≈ 1.4M rows/day → confirm retention days with user (Q8) |
| Large cluster ⇒ giant single page | Low×Med | `page_size=500` + pagination loop |
| Secret accidentally written to `app_config` | Med×High | Secrets are not fields of `RuntimeConfig` ⇒ `model_validate` drops them; introspection test asserts the field set |
| Bad config saved ⇒ monitor silently watches nothing | Med×High | Same validators for env + UI; phase 05 shows matched-queue count before save; corrupt data ⇒ env fallback |
| Config read mid-cycle ⇒ components disagree | Med×Med | Single `EffectiveConfig` snapshot per cycle threaded via `PollResult`; no component calls `config_service.get()` on its own |
| Concurrent edits clobber each other | Low×Med | `version` column + `ConfigConflict` → 409 in the UI |

**Rollback:** revert commit; `DROP TABLE queue_snapshots, queue_state, poll_runs, app_config, queue_rule_overrides, schema_migrations;` (pre-production, forward-only migrations by design). Dropping `app_config` alone is safe — the service re-seeds from env on next boot.

## Security Considerations

- Basic auth over HTTPS; `RABBITMQ_VERIFY_TLS=false` only for self-signed, must be logged as a warning at startup.
- RabbitMQ user needs `monitoring` tag only — no queue write/delete permissions. Never call `/api/queues/{vhost}/{name}/get` (destructive read; explicitly out of scope).
- Error messages stored in `poll_runs.error` must be truncated (<500 chars) and must not echo the Authorization header.
- DB credentials only via `DATABASE_URL` env.
- **Two-tier boundary:** `app_config.data` is non-secret by construction. Anyone with DB read access sees queue patterns and thresholds — never a credential.
- Config writes carry `updated_by`; phase 05 fills it from the authenticated dashboard user.

## Next Steps

- Blocks: phase 03 (consumes `PollResult` + `previous` state + `cfg` + overrides), phase 05 (Config screen reads/writes `app_config` + `queue_rule_overrides` through this service).
- Follow-up: measure real payload/poll duration on the cloud cluster to finalize `poll_interval_seconds` and `page_size`.

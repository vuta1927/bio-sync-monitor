# Code Review — Phase 02: Poller + Storage + Runtime Config (commit 651b8bf)

## Scope
- `app/db/**` (pool, migrate, 2 migrations, 5 repos), `app/config/{runtime_model,config_service}.py`, `app/rabbitmq/{mgmt_client,queue_sample,queue_filter}.py`, `app/poller/{poll_service,retention_service}.py`, `app/main.py` lifespan, 5 new test files. ~1370 LOC added.
- Checked against `phase-02-management-api-client-and-storage.md` requirements + phase-03 seam needs.
- 46/46 tests pass, ruff clean, live-verified per task brief (not re-run here).

## Overall Assessment
Solid implementation. Matches plan spec closely: %2F encoding + raw-path test, both pagination shapes, defensive mapper, structural secret exclusion (introspection test present), advisory lock, single-flight, stop-aware sleeps, versioned idempotent migrations, degrade-not-crash config. No critical issues. One high-priority semantic gap in config merge that will bite phase 05.

## Critical Issues
None.

## High Priority

### H1. Config "env defaults ⊕ DB overlay" is actually "class defaults ⊕ full replace" — partial saves silently reset fields
`config_service.py:59` `save()` does `RuntimeConfig.model_validate(overlay)` standalone: any field absent from the posted overlay reverts to the **pydantic class default**, not the env-seeded value and not the current DB value. `reload()` (line 46) has the same property: a stored row missing a key (e.g. field added in a later release, or a partial save) resolves to class default, ignoring `from_settings` env values. Today this is masked because `seed_if_absent` stores a full dump, but:
- Phase 05 UI must POST the *complete* config on every save or it will wipe customizations (e.g. `save({"poll_interval_seconds": 45})` resets `include_patterns` to `["*"]`, `exclude_patterns` to `["amq.*"]` — observable in `test_db_overlay_wins_over_env` which passes only because it never checks the other fields).
- Adding a RuntimeConfig field in phase 03/04 with an env-derived seed: existing DB rows will yield the class default, contradicting the plan's "env defaults ⊕ DB overlay (DB wins)".

Fix: merge before validate — `RuntimeConfig.model_validate({**self._env_default.model_dump(), **data})` in `reload()`, and `{**self._cached.runtime.model_dump(), **overlay}` (or env-default base) in `save()`. Or explicitly document the full-replace contract in the phase-05 plan so the UI always posts the full form. Decide now; changing semantics after phase 05 ships is a breaking change.

## Medium Priority

### M1. Advisory lock never re-verified — lock silently lost on Postgres restart
`poll_service.py:74-94` acquires `pg_try_advisory_lock` once on a pool connection held for process lifetime. Session advisory locks vanish when the session dies (PG restart, network blip, idle-timeout proxy). The loop never touches `conn` again until shutdown, so: lock lost → a second instance can acquire it → both poll → duplicate snapshots/state churn, and in phase 03+ duplicate DLQ events/alerts. Cheap fix: once per cycle `SELECT pg_try_advisory_lock($1)` on the same conn (re-acquiring on the same session is a no-op returning true; if the conn is dead it raises → reacquire loop). Low likelihood in the documented single-instance deploy, but the lock exists precisely for the two-instance mistake.

### M2. Shutdown finally block: `suppress(Exception)` does not cover `CancelledError`; `pool.release` can be skipped
`poll_service.py:89-94` — if the task reaches finally via cancellation (main.py's 10s-timeout backstop, e.g. poll stuck in a slow HTTP read longer than 10s) and a second cancellation lands during the unlock await, `CancelledError` (BaseException) escapes `suppress(Exception)`, skipping `await self._pool.release(conn)`. `await pool.close()` in main.py then waits forever for the unreleased connection — shutdown hang with no timeout. Py 3.11+ single-cancel semantics make this narrow, but it's brittle. Fix: wrap release in its own `finally` (or `suppress(BaseException)` around the unlock), and/or bound `pool.close()` with `asyncio.wait_for` / fall back to `pool.terminate()`.

### M3. `from_api` explodes on explicit `null` values — one malformed queue kills the whole cycle
`queue_sample.py:32-35` — `int(raw.get("messages", 0))` handles a *missing* key but `int(None)` raises `TypeError` when the API returns `"messages": null` (seen on queues in down/unsynced state during node restarts — exactly when monitoring matters most). The exception aborts `_fetch_and_persist` for **all** queues; cycle recorded as failed, no data persisted. Same for `int(payload.get("page_count", 1))` in `mgmt_client.py:78` if `page_count: null`. Fix: `int(raw.get("messages") or 0)` pattern (already used for `stats`/rates — extend it). Consider per-queue try/except so one bad queue doesn't zero the cycle.

## Low Priority

- **L1 Partial persistence:** `_fetch_and_persist` runs snapshot insert, state upsert, poll_runs insert on separate pool connections — no cross-statement transaction. Failure between them leaves snapshots without matching state/run row. Each `executemany` is atomic (asyncpg), and phase-03 rules tolerate stale `previous`, so acceptable; note if invariants tighten later.
- **L2 Unlock-without-hold:** stop during the lock-wait loop → finally still runs `pg_advisory_unlock` → returns false + emits a Postgres-side WARNING each shutdown of a standby instance. Track "acquired" in a bool and skip.
- **L3 Migration runner not concurrency-safe:** two instances first-booting simultaneously both run `001` (`CREATE TABLE` without `IF NOT EXISTS`) → one crashes at startup. Tiny window; `pg_advisory_xact_lock` around the runner removes it.
- **L4 All-or-nothing across vhosts:** with multiple configured vhosts, one vhost 404/failing aborts the cycle for all. Plan doesn't require partial success; flagged as a known behavior.
- **L5 `/healthz` `config_version`** reports the DB row version even when a corrupt row forced env-fallback (`reload()` line 52 keeps `row["version"]`). Misleading pair; consider exposing `config_source` too.
- **L6 `override_repo.list_all()` returns `params` as a JSON *string*** (no asyncpg jsonb codec registered) — phase 03 must `json.loads` it; easy to forget since it's typed `Record`. Consider decoding in the repo (config_repo already handles both shapes).
- **L7 Plan deviation (accepted):** `EffectiveConfig` carries no secrets, contrary to plan step 3 ("runtime ⊕ secrets at access time"); consumers use `Settings` directly. Fine — arguably safer — but phase 04 (telegram token) should be told the seam is `Settings`, not `EffectiveConfig`.
- **L8 Retention first-run:** initial deploy against a long-lived DB does one unbounded `DELETE`; fine at current scale (~1.4M rows/day), batch if it ever blocks.

## Phase-03 Seam Check (PollResult sufficiency) — PASS
- DLQ publish-counter detection: `QueueSample.publish_total` (nullable) + `PrevState.publish_total` + `messages`/`is_dlq` persisted in `queue_state` → the phase-03 truth table (publish-counter vs messages-delta fallback) is fully computable. First-sighting = key absent from `previous` dict. ✓
- Scrape-fail freeze: `PollResult.ok` + `error` + `consecutive_failures` present; `poll_runs` rows written on failure (suppressed only when DB itself is down — acceptable, phase-03 tracker seeding from `poll_runs` will undercount only in DB-outage windows). ✓
- `cfg` rides along frozen; `previous` is loaded pre-upsert (correct ordering at `poll_service.py:124-126`). ✓
- Gap none blocking. Note: failed cycles yield empty `samples`/`previous` — fine since engine freezes on `not ok`.

## Positive Observations
- `%2F` test asserts `request.url.raw_path` — the right thing (httpx would re-decode `.path`).
- Secret exclusion is genuinely structural + regression-tested via `model_fields` regex; `extra="ignore"` drops posted secrets, verified by test.
- Stop-aware `_sleep` via `wait_for(stop.wait())` gives immediate shutdown without cancellation in the happy path.
- Error truncation enforced twice (service + repo); auth header never enters error strings; `read-only endpoints only` documented in client.
- `page_count=0` / missing `page_count` edge both break the pagination loop correctly.
- Config repo passes `json.dumps` + `::jsonb` and reload handles both str/dict row values — correct for codec-less asyncpg.

## Recommended Actions (prioritized)
1. Decide + implement config merge semantics (H1) before phase 05 UI work starts; add a test saving a partial overlay and asserting untouched fields survive.
2. Re-verify advisory lock once per cycle (M1) — 3 lines.
3. Harden shutdown finally (M2): separate `finally` for `pool.release`, timeout on `pool.close()`.
4. Null-safe int coercion in `from_api` + `page_count` (M3).
5. Note L6/L7 in phase-03/04 plan files so consumers aren't surprised.

## Metrics
- Tests: 46/46 pass (per brief). Lint: ruff clean. Type coverage: not measured (no mypy config in scope).

## Unresolved Questions
1. Is the intended `save()` contract full-document PUT (UI posts everything) or merge-patch? H1 fix depends on the answer.
2. Should a lost advisory lock stop this instance's polling (defer to the new owner) or force reacquisition? Affects M1 fix shape.

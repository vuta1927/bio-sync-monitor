# Phase 05 — Web Dashboard, Reports, Runtime Config Screen

## Context Links

- Overview: [plan.md](./plan.md) | Prev: [phase-04](./phase-04-alert-engine-and-telegram.md)
- **Design source of truth (approved):** `./visuals/dashboard-mockups.html` — 6 screens: Overview, Queues, DLQ Events, Alerts, Reports, Config. Layout, wording, and status colours come from there; deviations must be noted in this file.
- Research: `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md` §4 (dashboard/report options)

## Overview

- **Priority:** P2
- **Status:** Pending
- **Effort:** 9h
- Server-rendered dashboard on the same FastAPI process: live queue table, DLQ event timeline, alert history, notification log, daily/weekly summary reports, **and the runtime Config screen** (4 sections + test-connection / matched-queues preview / telegram test-send / save bar). HTTP Basic auth. No npm, no SPA, no build step.

## Key Insights

- All report data already exists in Postgres — reports are **SQL, not new pipelines**. Do not introduce an aggregation service (YAGNI).
- Jinja2 + a 10-line `fetch()` auto-refresh beats a JS framework here: 4 pages, read-only, single operator audience.
- **Queries must be bounded.** `queue_snapshots` grows ~1.4M rows/day at 500 queues; every dashboard query needs an explicit time bound + `LIMIT`, and must ride an existing index.
- The "current" queue table should read `queue_state` (1 row/queue), **not** `queue_snapshots` — O(queues) instead of O(history).
- Daily/weekly summaries scan a lot; add a covering index and cap the range (default 30d) rather than pre-computing rollup tables (add rollups only if a query exceeds ~1s in practice).
- Dashboard leaks queue topology ⇒ Basic auth on by default (`secrets.compare_digest`, ~20 LOC). Not gold-plating; cheaper than the risk. **With the Config screen the dashboard is no longer read-only** — auth stops being a nicety and becomes required.
- **The Config screen must never render or accept secrets.** Server-side, the response model is `RuntimeConfig` (which structurally lacks secret fields) plus a separate `secrets_status` block carrying only `{configured: bool, masked_hint: str}`. A masked value the UI could round-trip back is a leak waiting to happen.
- **"Matched queues preview" must call the same `queue_filter.select()` the poller uses.** A second matching implementation would drift and the preview would lie precisely when it matters.
- **Preview runs against unsaved form values** — otherwise the operator cannot check patterns before committing them. So the endpoint takes candidate patterns in the request body, not from the DB.
- **Save is whole-form** (matches the mockup's save bar) ⇒ optimistic concurrency via `version`; a stale form gets 409 rather than silently clobbering someone else's edit.
- Test-connection and test-send are outbound side effects behind an HTTP button ⇒ auth + cooldown + no unbounded retries.
- Config changes are ops-critical ⇒ record `updated_by` + `updated_at` (mockup shows "last modified by/at"). Single shared login means the actor is only as granular as the account (noted as an open question).

## Requirements

**Functional**
- `GET /` — overview: cluster reachability + last poll time, counters (queues monitored, active alerts, DLQ events today), table of queues (vhost, name, messages, ready, unacked, consumers, rates, DLQ flag, last update), sortable client-side, auto-refresh 15s, filter box.
- `GET /dlq` — DLQ event timeline (paginated, filter by queue + date range) + per-day counts for the last 30d.
- `GET /alerts` — alert history (state, rule, queue, first_seen, started_at, resolved_at, duration, notify_count) + notification log tab.
- `GET /reports` — daily summary (last 30d) and weekly summary (last 12w): DLQ events count, alert count by rule, total firing minutes, top offending queues.
- `GET /config` — Config screen, 4 sections per the mockup:
  1. **Connection** — mgmt URL + username masked/read-only (env), watched vhosts (tag input), poll interval; header shows connection pill + "test connection" button.
  2. **Queue & DLQ** — auto-discover toggle, include / exclude / DLQ pattern tag inputs, live "matched N queues (X normal + Y DLQ) · Z excluded" strip + "view matched list".
  3. **Alert rules** — per-rule enable + thresholds (no-consumer, DLQ, scrape-fail, optional high-backlog) + **per-queue override table** (add / edit / delete rows).
  4. **Channels & anti-spam** — batch window, repeat interval, send-resolved toggle; Telegram card (token masked from env, editable chat id, "send test" + last-test timestamp) and SMTP card (phase 06; rendered disabled until then).
  Plus: sticky save bar showing unsaved-change count with Save / Discard, and "last modified by X at Y" in the top bar.
- `GET /api/*` JSON endpoints backing each page (also usable for future integrations).
- `POST /api/poll-now` — manual poll trigger (single-flight guarded), for ops verification.
- Config endpoints: `GET /api/config`, `PUT /api/config`, `GET|POST|PUT|DELETE /api/config/overrides[/{id}]`, `POST /api/config/preview-matches`, `POST /api/config/test-connection`, `POST /api/config/test-message`.
- `GET /healthz` stays unauthenticated (container healthcheck); everything else behind Basic auth when enabled.

**Non-functional**
- Every page renders <500ms with 30d of data.
- Zero external CDN dependencies (vendored CSS) — deploy host may lack general egress.
- Templates + routers each <200 LOC; SQL isolated in a report repo.

## Architecture

```
browser ──Basic auth──► FastAPI
   │                      ├ routes_pages.py  → Jinja2Templates → templates/*.html
   │                      ├ routes_api.py    → JSON (read paths)
   │                      └ routes_config.py → JSON (config read/write + actions)
   │                            ├ config_service.save()  ── validate → version check → DB
   │                            ├ queue_filter.select()  ── SHARED with poller (preview)
   │                            ├ mgmt_client.overview() ── test-connection + latency
   │                            └ test_sender.send_test()── telegram test (cooldown)
   │                            └ repositories: queue_state, snapshot, dlq_event, alert,
   │                                            notification, report, config, override
   └ static/app.js  : fetch(/api/...) every 15s, re-render table body, sort/filter
     static/config.js: dirty-tracking → save bar; PUT whole form; 409 → reload prompt
```

Pages render server-side on first load (works without JS); JS refreshes table bodies and drives the config form's dirty state.

**Config write flow**

```
form edit → dirty set grows → save bar appears
   Save → PUT /api/config {data, version}
            ├ 422 validation error → inline field errors, nothing saved
            ├ 409 version conflict → "changed by someone else, reload"
            └ 200 {version+1} → clear dirty set; next poll cycle picks it up (≤ poll interval)
```

## Related Code Files

**Create**
- `app/web/auth.py` — Basic auth dependency (`compare_digest`, disabled via config), exposes `current_actor` for audit fields
- `app/web/routes_pages.py` — `/`, `/queues`, `/dlq`, `/alerts`, `/reports`, `/config`
- `app/web/routes_api.py` — `/api/queues`, `/api/dlq-events`, `/api/alerts`, `/api/notifications`, `/api/reports/daily`, `/api/reports/weekly`, `/api/poll-now`
- `app/web/routes_config.py` — config read/write + `preview-matches`, `test-connection`, `test-message`, override CRUD
- `app/web/config_schemas.py` — request/response models (`ConfigResponse{data, version, updated_by, updated_at, secrets_status}`, `ConfigUpdateRequest{data, version}`, `PreviewRequest`, `TestMessageRequest`)
- `app/web/templates/base.html`, `overview.html`, `queues.html`, `dlq.html`, `alerts.html`, `reports.html`, `config.html`, `_queue_table.html`, `_config_section_*.html` (4 partials, keeps each file <200 LOC)
- `app/web/static/app.js`, `app/web/static/config.js`, `app/web/static/app.css` (vendored minimal CSS)
- `app/db/repositories/report_repo.py` — daily/weekly aggregate SQL
- `app/db/migrations/005-report-indexes.sql`
- `tests/test_web_auth.py`, `tests/test_api_endpoints.py`, `tests/test_report_queries.py`, `tests/test_config_endpoints.py`, `tests/test_config_secret_leak.py`

**Modify**
- `app/main.py` — mount static, include routers, `Jinja2Templates` setup.
- `app/db/repositories/*` — add the list/paginate methods the pages need.

## Implementation Steps

1. **`005-report-indexes.sql`** — `CREATE INDEX ON dlq_events (queue, ts DESC);` `CREATE INDEX ON alerts (first_seen DESC);` `CREATE INDEX ON alert_notifications (channel, ts DESC);` (verify with `EXPLAIN` before adding; drop any that the planner ignores).
2. **`auth.py`** — `require_auth` dependency: if `dashboard_auth_enabled` false ⇒ no-op; else parse `Authorization: Basic`, `compare_digest` user+password, 401 with `WWW-Authenticate: Basic realm="bio-queue-monitor"`. Applied as a router-level dependency (not per-route, so no route can be forgotten). Returns the username as `actor` for `updated_by`.
3. **`report_repo.py`** — parameterized SQL, all with explicit range + limit:
   - `daily_summary(days)` — `date_trunc('day', ts AT TIME ZONE :tz)` over `dlq_events` (count, sum delta) LEFT JOIN alert counts per day.
   - `weekly_summary(weeks)` — same with `date_trunc('week', ...)`.
   - `top_queues(days, limit)` — DLQ events + alert count grouped by queue, ordered desc, `LIMIT 20`.
   - `alert_firing_minutes(days)` — `sum(coalesce(resolved_at, now()) - started_at)` per rule.
   All timezone conversion done in SQL using `display_timezone` so "day" means local day.
4. **`routes_api.py`** — thin: validate query params (`limit<=500` default 100, `offset`, `days<=90`, `queue`, `vhost`), call repo, return JSON. `POST /api/poll-now` calls `poll_service.trigger()` guarded by the existing `asyncio.Lock`; returns 409 if a poll is in flight.
5. **`routes_pages.py`** — render templates with the first page of data server-side (no blank-then-fetch flash).
6. **Templates** — `base.html` with sidebar nav matching the mockup (Overview / Queues / DLQ / Alerts / Reports / Config) + connection + last-poll badge. `_queue_table.html` partial reused by page render and JS refresh. Rows highlighted: red when `consumers==0 AND messages_ready>0`, amber when `is_dlq AND messages>0`.
7. **`app.js`** — ~60 LOC: `setInterval` fetch of the page's API endpoint, replace `<tbody>`, client-side sort on header click, filter input. No dependencies.
8. **`app.css`** — vendored minimal CSS reusing the mockup's palette/tokens. Committed to the repo, not fetched from a CDN.
9. **`config_schemas.py`** — `ConfigResponse{data: RuntimeConfig, version, updated_by, updated_at, secrets_status}` where `secrets_status = {rabbitmq_password: {configured, hint}, telegram_bot_token: {...}, smtp_password: {...}, dashboard_password: {...}}` — booleans + short masked hints ONLY, never the value. `ConfigUpdateRequest{data: RuntimeConfig, version: int}` — reuses the phase 02 model so validation is identical to env-boot validation.
10. **`routes_config.py`**
    - `GET /api/config` → current `RuntimeConfig` + version + audit + `secrets_status`.
    - `PUT /api/config` → validate (422 on error, field-level messages), `config_service.save(data, actor, expected_version)`, `ConfigConflict` ⇒ 409. Returns new version. Log a key-level diff with `actor`.
    - `POST /api/config/preview-matches` → body = candidate `{vhosts, auto_discover, include, exclude, dlq}`; fetch the current queue list from `queue_state` (cheap, no RabbitMQ round-trip), run the **shared** `queue_filter.select()`, return `{matched, normal, dlq, excluded, sample: [first 50 names]}`.
    - `POST /api/config/test-connection` → `mgmt_client.overview()` with a 5s timeout, return `{ok, latency_ms, rabbitmq_version, cluster_name}` or `{ok:false, error}`; 10s cooldown.
    - `POST /api/config/test-message` → `test_sender.send_test(channel, overrides, actor)`; 429 when on cooldown; returns `{ok, latency_ms, error}`.
    - Override CRUD: `GET/POST /api/config/overrides`, `PUT/DELETE /api/config/overrides/{id}`; validate `queue_pattern` non-empty, `rule` in known set or null, `params` keys in an allow-list.
11. **Config templates** — `config.html` composing 4 section partials per the mockup; secrets rendered as `<input disabled>` + "env var" pill; tag inputs for vhosts/patterns; override table with add/edit/delete rows; sticky save bar.
12. **`config.js`** — ~120 LOC: snapshot initial form state, diff on input ⇒ dirty count in the save bar, Discard restores the snapshot, Save PUTs `{data, version}` and handles 200/422/409; debounced (500ms) call to `preview-matches` whenever a pattern/vhost/auto-discover field changes; wire test-connection and test-message buttons with button-disable during flight.
13. **Tests** — auth (401 without header, 200 with, disabled mode bypass, wrong password 401); API endpoints against a seeded test DB (shape + limit clamping + `days` validation); report SQL correctness on fixture rows spanning a timezone boundary (asserts local-day bucketing, the classic off-by-one). Config: GET shape; PUT happy path bumps version + sets `updated_by`; PUT with stale version ⇒ 409; PUT with `poll_interval_seconds=1` ⇒ 422 and DB unchanged; **`test_config_secret_leak.py` asserts no secret value appears in any config response body or rendered page, and that posting a secret-named key is ignored**; preview returns the same counts as the poller's filter for the same inputs (property-style test over shared fixtures); test-message cooldown ⇒ 429; override CRUD round-trip + bad `params` key rejected.
14. `EXPLAIN ANALYZE` each report query on a table seeded with ~1M snapshot rows; record timings in `docs/system-architecture.md`.

## Todo List

- [ ] `005-report-indexes.sql` (validated with EXPLAIN)
- [ ] `auth.py` router-level Basic auth + `actor`
- [ ] `report_repo.py` daily/weekly/top-queues/firing-minutes SQL
- [ ] `routes_api.py` with param clamping + `/api/poll-now`
- [ ] `routes_pages.py` + templates (base, overview, queues, dlq, alerts, reports, config, partials)
- [ ] `config_schemas.py` (`secrets_status`, never secret values)
- [ ] `routes_config.py`: GET/PUT config, override CRUD, preview-matches, test-connection, test-message
- [ ] `config.html` + 4 section partials matching the mockup
- [ ] `config.js` dirty tracking, save bar, debounced preview, test buttons
- [ ] `app.js` refresh/sort/filter, `app.css` vendored from mockup tokens
- [ ] Row highlighting rules for stuck/DLQ queues
- [ ] Tests: auth, API shapes, report timezone bucketing, config CRUD/409/422, secret-leak, preview parity
- [ ] EXPLAIN ANALYZE on 1M-row dataset, timings recorded

## Success Criteria

- All 6 screens render with real data from the dev stack and match the approved mockup layout; nav works; no console errors.
- Unauthenticated request to `/` and `/config` ⇒ 401; `/healthz` ⇒ 200 (healthcheck unaffected).
- Overview table auto-refreshes every 15s without a full page reload; stuck queues visibly highlighted.
- DLQ page shows the events produced in phase 03 verification, filterable by queue and date.
- Alerts page shows lifecycle timestamps + duration for the alerts produced in phase 04.
- Reports page shows non-zero daily/weekly rows; an event published at 23:30 (+07) appears on that local day, not the next.
- Each report query <500ms on ~1M snapshot rows (EXPLAIN output archived).
- `/api/queues?limit=99999` clamps to 500 rather than dumping the table.
- No network requests to third-party domains (verified in browser devtools).

**Config screen**
- Editing the poll interval and saving ⇒ the next cycle uses it, **no restart**; the Overview "last poll" cadence visibly changes.
- Editing include/DLQ patterns ⇒ preview strip updates within ~500ms and its counts exactly equal what the poller selects on the following cycle.
- Saving from a stale tab (version behind) ⇒ 409 with a reload prompt; the other tab's changes survive intact.
- `poll_interval_seconds=1` ⇒ 422 with a field-level message; `app_config` unchanged.
- **No secret value appears anywhere** in `GET /api/config`, the rendered `/config` HTML, or logs — only `{configured: true, hint: "7912••••"}`. Posting `{"telegram_bot_token": "..."}` is silently dropped, and the env value still applies.
- "Test connection" shows OK + latency against dev RabbitMQ; with RabbitMQ stopped it shows a readable error, not a stack trace, and does not disturb the poll loop.
- "Send test message" delivers one Telegram message using the **unsaved** chat id typed in the form; second click within 30s ⇒ 429 with a friendly message; last-test timestamp updates.
- Adding override `etc.transaction.sync / no_consumer_backlog / for_minutes=2` ⇒ visible in the table and effective on the next cycle.
- Adding override with `alerts_enabled=false` ⇒ that queue stops producing alerts but still appears in the Queues table.
- Save bar appears only when something changed; Discard restores every field.
- "Last modified by/at" reflects the authenticated user and save time.

## Risk Assessment

| Risk | L×I | Mitigation |
|---|---|---|
| Unbounded query freezes the app process | Med×High | Mandatory limits/time bounds; server-side clamping; indexes verified by EXPLAIN |
| Dashboard exposes queue topology publicly | Med×High | Basic auth default-on + password required by config validator (phase 01); bind behind reverse proxy in phase 06 docs |
| Timezone off-by-one in daily reports | High×Med | Convert in SQL with explicit tz; dedicated boundary test |
| Heavy dashboard query starves the poll loop (same event loop) | Med×Med | asyncpg pool `max_size=5`; queries indexed; poll loop unaffected by pool exhaustion (own acquire with timeout + log) |
| SQL injection via filter params | Low×High | Parameterized asyncpg queries only; no f-string SQL (enforced in review) |
| Scope creep into charts/SPA | Med×Med | Tables + numbers only this phase; charts deferred until requested |
| **Secret leaked through the config API/page** | Med×High | `RuntimeConfig` structurally lacks secret fields; `secrets_status` carries booleans + hints only; dedicated leak test over responses and rendered HTML |
| **Misconfiguration via UI silently stops monitoring** (patterns match nothing) | Med×High | Live matched-count preview before save + same validators as env; 0 matches renders a warning strip; Overview shows "queues monitored: 0" |
| Concurrent edits clobber each other | Med×Med | `version` optimistic lock ⇒ 409 + reload prompt |
| Test buttons abused to spam Telegram / hammer RabbitMQ | Med×Med | Auth + per-action cooldown (30s send, 10s connect) + button disabled in flight |
| Config form drifts from the mockup | Med×Low | Mockup is the named design source of truth; deviations recorded in this file |
| `config.js` grows into an SPA | Med×Med | Hard cap: dirty-tracking + fetch only; no client-side routing/state library |

**Rollback:** revert commit; drop the added indexes. Poller/alerting keep running on the last saved `app_config` (or env defaults if the row is dropped) — the dashboard is not on the alerting path.

## Security Considerations

- Basic auth over HTTPS only — document TLS termination at the reverse proxy (phase 06).
- `compare_digest` for both user and password; generic 401 (no "user not found" leak).
- Jinja2 autoescape on (default for `.html`) — queue names never rendered raw.
- **Write endpoints now exist** (`PUT /api/config`, override CRUD, `poll-now`, `test-connection`, `test-message`) — all behind router-level auth, all logging `actor`.
- No cookies/sessions ⇒ no CSRF surface (Basic auth headers are not sent cross-site by browsers on form posts); if session auth is ever added, CSRF tokens become mandatory — noted for the future.
- Secrets are never returned, never accepted, never rendered; only `configured` + short hint.
- Config writes are audited (`updated_by`, `updated_at`, key-level diff in logs) — the only mutation surface in the product.

## Next Steps

- Blocks: nothing (phase 06 independent), but docs/deployment in phase 06 reference the dashboard URL, auth, and the Config screen; the SMTP card is enabled in phase 06.
- Deferred (only if asked): charts, CSV export, per-queue drilldown with sparklines, per-user logins/audit trail.

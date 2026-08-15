# Phase 05 code review and parity — API, auth, Razor dashboard

Scope: all Phase 5 files across 3 chunks (auth+read API, config write API, Razor pages+assets). Reviewed against `app/web/**`, `contracts/http/routes.json`, `contracts/http/representative-responses.json`, `contracts/ui/required-selectors.json`.

## Bugs found and fixed

### 1. `GET /healthz` returned plain-text "Healthy", never checked DB — security/ops-relevant
`Program.cs` used the default ASP.NET Core `AddHealthChecks()`/`MapHealthChecks("/healthz")` middleware with zero registered checks. That returns `Content-Type: text/plain`, body `"Healthy"`, and never touches Postgres — it does not match `healthz()` in `app/main.py` (JSON body, live `SELECT 1`, `"degraded"` status on DB failure) or `contracts/http/representative-responses.json`'s `healthz_200: {"status":"ok","database":"ok"}`. This was tracked as an open item in the deviation ledger (DEV-002, "Accepted temporary deviation... must be replaced before Phase 5 exit") and was never closed.

Fix: added `src/BioQueueMonitor/Web/Api/HealthEndpoints.cs` — a plain minimal-API `GET /healthz` (still mapped outside every auth group, so it stays public) that runs a 2s-timeout `SELECT 1` against the registered `NpgsqlDataSource` and returns `{"status":"ok"|"degraded","database":"ok"|"error"}`. Updated `Program.cs` to use it instead of the health-check middleware. Full Python field set (`version`, `uptime_s`, `config_version`, `last_poll_at`) intentionally not ported — no contract or test requires those extra fields, and reproducing Python's pre-lifespan "db_ok key absent" window doesn't map onto how DI wires `NpgsqlDataSource` in this app.

Added `tests/BioQueueMonitor.IntegrationTests/HealthzEndpointTests.cs` (3 new tests: real-DB success, unreachable-DB degraded, no-auth-required) as the regression test. DEV-002 updated to Resolved.

### 2. `POST /api/config/overrides` silently created disabled overrides when `alerts_enabled` was omitted — security/correctness
Python's `OverrideRequest.alerts_enabled: bool = True` (Pydantic default). The C# `OverrideRequest` record declared `bool AlertsEnabled` with **no** C# default value in the primary constructor. Confirmed empirically: System.Text.Json's constructor-based record deserialization binds a JSON-absent parameter with no explicit default to `default(bool)` = `false`, not to "leave unset" — so any client (including the Config screen's JS, if it ever omits the field) that POSTs an override without `alerts_enabled` silently got a disabled override instead of the Python-parity enabled one. An existing test (`OverridePutUpdatesExistingRow`) already sent a request without the field but never asserted on `alerts_enabled`, so it slipped through.

Fix: added `= true` (and `= null` for `Params`/`Note` to match the same pattern) to `OverrideRequest`'s constructor in `ConfigOverrideEndpoints.cs`. Added `OverrideCreateWithoutAlertsEnabledFieldDefaultsToTrue` to `ApiConfigOverrideEndpointTests.cs` as the regression test.

Not logged as a deviation-ledger row — this was an accidental defect now fixed to match Python exactly, not a deliberate divergence.

## Chunk-by-chunk findings

**Chunk 1 (auth + read API)** — clean except item 1 above.
- `BasicAuthHeaderParser`/`BasicAuthEndpointFilter`: constant-time compare verified genuinely constant-time — both username and password checks always execute (`&`, not `&&`), and a length mismatch still runs a same-shape `CryptographicOperations.FixedTimeEquals` call before failing rather than early-returning. Matches `secrets.compare_digest` semantics in `app/web/auth.py`.
- Query clamps (`QueryClamp.Clamp`) verified against every call site in `AlertEndpoints`/`DlqEventEndpoints`/`NotificationEndpoints`/`ReportEndpoints` — bounds (`limit` 1-500, `days` 1-90, `weeks` 1-52) match `_clamp()` call sites in `app/web/routes_api.py` exactly.
- Response shapes (`QueuesResponse`, `AlertResponseItem` incl. `duration_s` calc, `DlqEventsResponse`, `NotificationsResponse`, report wrappers) verified field-by-field against `_queue_json`/`_alert_json`/handler bodies in `app/web/routes_api.py` — snake_case names and null/date handling match.
- `poll-now` 409 body/status matches `app_poll_now()`.

**Chunk 2 (config write API)** — one bug (item 2 above), otherwise clean.
- Re-derived the secret-non-leak guarantee myself rather than trusting prior self-report: `RuntimeConfig` (`Configuration/RuntimeConfig.cs`) has **no** secret-named properties at all, and `ConfigJson.cs` sets `UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip` — so a PUT body containing `telegram_bot_token`/`rabbitmq_password`/etc. is dropped during `merged.Deserialize<RuntimeConfig>()` in `ConfigService.Merge`, matching Pydantic's `model_config = ConfigDict(extra="ignore")` in `app/config/runtime_model.py` exactly. Read `tests/test_config_secret_leak.py` line-by-line against `ApiConfigCoreEndpointTests.cs`/`RazorPagesTests.cs` — all 7 Python cases have C# HTTP-level counterparts except 2 (see parity manifest gaps below).
- `SecretsStatusBuilder.Hint()`/`Build()` matches `_hint()`/`build_secrets_status()` in `app/web/config_schemas.py` verbatim (4-char prefix + 8 bullets, `dashboard_password` deliberately excluded with the same rationale in both doc comments).
- 409/422 error envelopes (`DetailBody`, `ValidationErrorBody{field,message}`) match `contracts/http/representative-responses.json`'s `config_stale_409`/`config_invalid_422` shapes and FastAPI's `{"detail": [...]}` 422 convention.
- Override CRUD validation (`Validate()` in `ConfigOverrideEndpoints.cs`) matches `_validate_override()` byte-for-byte on rule names (`KnownRules` values cross-checked against each rule class's `Name`/`RuleName` constant) and the `unknown param keys: ['a', 'b']`-style error string formatting.
- `wwwroot/app.css`, `app.js`, `config.js` verified **byte-identical** to `app/web/static/*` via `diff -q` (not trusted from a prior report) — no differences.

**Chunk 3 (Razor Pages)** — no auth gap found.
- `RazorPageBasicAuthFilter` wraps `BasicAuthEndpointFilter.InvokeAsync` via a synthesized `EndpointFilterInvocationContext` and is registered globally through `AddRazorPages(options => options.Conventions.ConfigureFilter(...))` in `Program.cs` — applies to every page route with no opt-out mechanism, mirroring the `/api` group-level filter. `IAsyncPageFilter.OnPageHandlerExecutionAsync` runs before the page handler body executes (before any DB query), so an unauthenticated request never reaches a handler. Confirmed `app.UseStaticFiles()` (serving `app.css`/`app.js`/`config.js`) is intentionally outside the filter — matches Python's separate unauthenticated `/static` mount in `app/main.py`. No page/asset route slips through unauthenticated that shouldn't, and static assets aren't incorrectly gated.
- `RazorPagesTests.cs` covers all six pages for both the 200/authenticated and 401/unauthenticated cases, required DOM selectors (cross-checked all 18 against `contracts/ui/required-selectors.json` — all present), and the config-page secret-leak guarantee.
- No `@Html.Raw`/`IHtmlContent` usage anywhere in `Pages/**/*.cshtml` — Razor's default auto-encoding is intact everywhere, no XSS surface introduced.
- Fixed page-model query params (days=14/limit=100/offset=0 for DLQ, limit=100/offset=0+notif limit=50 for alerts, 30/12/30/30 for reports) verified against the corresponding `page_*()` handlers in `app/web/routes_pages.py` — exact matches.
- `_Layout.cshtml`'s `nav.MgmtUrl` renders `RabbitMqManagementUrl` (not credential-bearing) — matches Python's `_nav_ctx()`.

## Deviation ledger

One row updated: **DEV-002** (health readiness) changed from "Accepted temporary deviation" to **Resolved**, with the fix described above and `HealthzEndpointTests` as the regression test.

No new rows added. The `RazorPageBasicAuthFilter` architecture was evaluated per the task's explicit guidance and correctly is *not* a deviation — it's a same-behavior adapter for a different framework's filter pipeline, not a behavioral divergence.

## Parity manifest

Restricted to `tests/test_api_endpoints.py`, `tests/test_config_endpoints.py`, `tests/test_config_secret_leak.py`, `tests/test_health_endpoint.py` (38 entries total, all previously `pending`). Patched via `plans/reports/.../patch_parity_manifest.py`-style script (not manual edits), applied and verified in-repo.

| Source file | Consolidated | Pending | Notes |
|---|---|---|---|
| `test_api_endpoints.py` | 8 | 1 | gap: `test_poll_now_logs_actor` — no C# test asserts the actor appears in the manual-poll audit log line |
| `test_config_endpoints.py` | 13 | 4 | gaps: `test_test_connection_ok` (no success-path test — fixture always points at an unreachable mgmt URL), `test_test_message_delivers_using_unsaved_target` (no test proves the override value is actually used, only that ok=false), `test_test_connection_logs_actor`, `test_delete_override_logs_actor` (no actor-in-log-line assertions) |
| `test_config_secret_leak.py` | 5 | 2 | gaps: `test_env_secret_still_applies_after_drop` (no C# analogue to Python's `app.state.settings` mutation check), `test_unconfigured_secret_shows_empty_hint` (no direct test of `SecretsStatusBuilder` for the unconfigured case) |
| `test_health_endpoint.py` | 1 | 4 | `test_healthz_ok_without_lifespan` consolidated to the new `HealthzEndpointTests`; the other 4 (`test_startup_config_dump_masks_all_secrets`, 3× `test_redact_*`) are a genuine **feature gap**, not just a test gap — the C# port has no equivalent of Python's `app/logging_setup.py::redact()` startup config-dump-and-mask utility at all. Not implemented in this review pass; flagging for a future phase/explicit decision, since it's a defense-in-depth log-hygiene feature, not user-facing behavior covered by any HTTP contract |

Total manifest: 162 consolidated (was 135), 67 pending (was 94).

## Verification (re-run after fixes)

1. `dotnet build BioQueueMonitor.slnx -c Release` — 0 warnings, 0 errors.
2. `dotnet format BioQueueMonitor.slnx --verify-no-changes` — clean.
3. `dotnet test --project tests/BioQueueMonitor.UnitTests -c Release --no-build` — 200/200 pass.
4. `dotnet test --project tests/BioQueueMonitor.IntegrationTests -c Release --no-build` — 77/77 pass (73 baseline + 4 new: 3 `HealthzEndpointTests` + 1 `OverrideCreateWithoutAlertsEnabledFieldDefaultsToTrue`).

## Files touched

- `src/BioQueueMonitor/Web/Api/HealthEndpoints.cs` (new)
- `src/BioQueueMonitor/Program.cs` (removed default health-check middleware, wired new endpoint)
- `src/BioQueueMonitor/Web/Api/ConfigOverrideEndpoints.cs` (default `alerts_enabled`/`params`/`note`)
- `tests/BioQueueMonitor.IntegrationTests/HealthzEndpointTests.cs` (new)
- `tests/BioQueueMonitor.IntegrationTests/ApiConfigOverrideEndpointTests.cs` (new regression test)
- `plans/260815-0915-dotnet10-parity-rewrite/deviation-ledger.md` (DEV-002 → Resolved)
- `plans/260815-0915-dotnet10-parity-rewrite/parity-manifest.json` (38 entries updated)

## Unresolved questions

- Should the startup config-dump-and-redact feature (`app/logging_setup.py::redact()` + `test_startup_config_dump_masks_all_secrets`/3 `test_redact_*` tests) be ported in a future phase, or is it accepted as Python-only defense-in-depth that the C# port doesn't need (e.g. because C# never logs a full settings dump at startup in the first place)? Left as 4 pending manifest entries pending a decision.
- The 4 actor-in-log-line assertions (`test_poll_now_logs_actor`, `test_test_connection_logs_actor`, `test_delete_override_logs_actor`) and the test-connection success-path test are straightforward to add if the team wants full manifest closure — not added here since the underlying behavior is already correct (the `LoggerMessage` calls exist and pass the right actor), only the assertion coverage is missing.

**Status:** DONE_WITH_CONCERNS
**Summary:** Reviewed all Phase 5 files across 3 chunks against Python source and contracts; found and fixed 2 genuine bugs — `/healthz` returned plain-text with no DB check (closes DEV-002, security/ops-relevant) and `POST /api/config/overrides` silently defaulted `alerts_enabled` to `false` when the field was omitted (security-relevant: silently creates disabled alert overrides). Both fixed with regression tests; full verification loop (build/format/200 unit/77 integration tests) passes clean. Constant-time auth compare, secret-leak prevention (`GET /api/config`, `/config` page HTML), query clamps, error envelopes, override validation, and the Razor auth-filter adapter were all independently re-derived and confirmed correct — no gaps found there. Parity manifest for the 4 in-scope Python test files updated to 162/229 consolidated total; remaining 5 pending-with-gap items in this scope are genuine coverage/feature gaps (actor-in-log assertions, test-connection success path, and the entirely-unported startup redact/log-masking feature) flagged for a future decision, not silently claimed as done.

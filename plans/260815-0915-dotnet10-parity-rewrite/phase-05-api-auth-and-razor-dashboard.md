# Phase 05 — API, Authentication, and Razor Dashboard

## Context Links

- [Plan](./plan.md) | [Current web layer](../../app/web/) | [Mockup](../260814-1051-rabbitmq-cloud-queue-monitor/visuals/dashboard-mockups.html)

## Overview

- **Priority:** P1
- **Status:** Complete
- **Effort:** 7h
- Port all API/page routes and six screens while retaining browser assets and operator workflow.

## Requirements

- Exact paths, verbs, JSON snake_case, query clamps, status codes, error envelope, auth challenge and null/date behavior.
- Shared HTTP Basic parity: constant-time compare, public `/healthz`, all pages and `/api/*` protected.
- Razor keeps DOM IDs/classes/data attributes. Reuse JS/CSS unchanged first.
- Config UI keeps merge-patch, versioning, preview, tests, override CRUD and actor logging.
- Health readiness includes DB/migrations.

## Architecture

- Minimal API route groups for `/api` and `/api/config`; thin handlers.
- Razor PageModels call services/repositories, not loopback HTTP.
- Shared queue selector serves poller and preview.
- Explicit JSON snake_case, UTC and unknown-input behavior.

## Related Files

- **Create:** auth, endpoints, Razor pages/partials, `wwwroot/`, tests.
- **Reference/copy:** Jinja templates, static assets, schemas, mockup.
- **Delete:** none.

## Implementation Steps

1. Implement Basic handler/policy and boundary tests.
2. Port read/report/manual-poll APIs and golden JSON.
3. Port config APIs, validation, errors, cooldowns and audit.
4. Port layout/six pages; copy assets.
5. Add DOM selector/sanitization snapshots and browser config smoke.
6. Map health and verify auth exclusions.

## Todo

- [x] Implement Basic auth/policies
- [x] Port read/report/manual poll APIs
- [x] Port config/override APIs
- [x] Port six Razor pages/assets
- [x] Prove JSON/DOM/auth parity

## Progress Evidence

- Basic auth: constant-time compare (`CryptographicOperations.FixedTimeEquals`, both username and password always checked), 401 + `WWW-Authenticate` challenge, `/healthz` public, all `/api/*` and all page routes protected (Minimal API via `IEndpointFilter`, Razor Pages via a verified-no-gap `IAsyncPageFilter` adapter reusing the same compare logic).
- Read API: queues/dlq-events/alerts/notifications/reports (daily/weekly/top-queues/firing-minutes)/poll-now, query clamps (limit 1-500, days 1-90, weeks 1-52) matching Python exactly, 409 on in-flight poll, actor logged.
- Config write API: GET/PUT `/api/config` (merge-patch, optimistic-concurrency 409, validation 422), preview-matches, test-connection, test-message (unsaved target, 30s cooldown), override CRUD — all secret-free by construction (`RuntimeConfig` carries no secret fields, `ConfigJson` skips unmapped keys).
- Six Razor pages (`/`, `/queues`, `/dlq`, `/alerts`, `/reports`, `/config`) with byte-identical `app.css`/`app.js`/`config.js` (verified via `diff`), all DOM selectors from `contracts/ui/required-selectors.json` present, no `@Html.Raw` anywhere (auto-encoding intact, no XSS surface).
- Manually smoke-tested the live app in a browser against real dev Postgres/RabbitMQ: all six pages render correct data, config page shows masked secrets only, manual poll-now button works end-to-end through the real API, no console errors.
- Code review found and fixed two real bugs: `/healthz` was still the Phase-1 placeholder (plain-text, no DB check) — closed DEV-002 with a proper JSON health check hitting Postgres; `POST /api/config/overrides` silently defaulted `alerts_enabled` to `false` when omitted instead of Python's `true` default — fixed with a regression test.
- Full verification gate green: locked restore, `dotnet format --verify-no-changes` clean, Release warnings-as-errors build (0/0), unit tests 200/200, integration tests 77/77.
- Deviation ledger: DEV-002 resolved; DEV-007 added for one deliberately-not-ported feature (Python's startup config-dump log redaction — accepted because the C# port never logs the full config at all, so the underlying "no secrets in logs" property holds by a different mechanism). Parity manifest: 162/229 consolidated, 4 marked `deviation` (DEV-007), 63 pending (Phase 6-7 material plus a handful of documented minor coverage gaps — actor-in-log assertions, one test-connection success-path test — noted, not blocking). See [phase-05 code review and parity report](./reports/260815-1543-phase-05-code-review-and-parity.md).

## Success Criteria

- Existing JS operates without behavioral rewrite.
- Golden responses match fields/types/status.
- Six pages match approved mockup semantically/visually.
- Write endpoints authenticate/log actor; secrets never render.

## Risks and Security

- Never use raw Razor output for queue/config data.
- Basic auth requires TLS and strong-password validation.
- Document/test CSRF assumption for Basic-protected JSON mutation endpoints.

## Unresolved Questions

- None.

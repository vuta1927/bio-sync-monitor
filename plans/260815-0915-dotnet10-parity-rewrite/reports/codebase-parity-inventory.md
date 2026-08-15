# Codebase Parity Inventory

## Summary

- Current system: 49 Python application files, 5 forward-only SQL migrations, 6 HTML screens, 2 alert channels, 18 JSON/config endpoints plus `/healthz`, 229 tests.
- Rewrite retains one process, one RabbitMQ cluster, one PostgreSQL database, one active poller, and current operator workflow.

## Contract Inventory

### HTTP and UI

- Pages: `/`, `/queues`, `/dlq`, `/alerts`, `/reports`, `/config`.
- Read APIs: queues, DLQ events, alerts, notifications, four report endpoints.
- Write APIs: manual poll; config optimistic update; preview; RabbitMQ test; channel test; override create/update/delete.
- Auth: shared HTTP Basic on pages and `/api/*`; `/healthz` public.
- Existing `app.css`, `app.js`, `config.js` and approved six-screen mockup remain source of truth.

### Database

- Tables: `schema_migrations`, `queue_snapshots`, `queue_state`, `poll_runs`, `app_config`, `queue_rule_overrides`, `dlq_events`, `alerts`, `alert_notifications`.
- Existing migration filenames and schema remain valid. .NET runner records the same filenames.
- Critical constraints: single config row; active-alert partial unique index; `(vhost, queue)` identity; JSONB fields; bigint alert-id arrays.

### Behavioral Invariants

- One immutable effective-config snapshot per cycle.
- Poll failure freezes resolution; scrape-failure rule still progresses.
- DLQ uses publish counter first, depth delta fallback, and handles counter reset.
- Pending/firing/resolved transitions preserve exact boundary behavior.
- Queue removal/pattern exclusion resolves silently.
- Batch count/window, repeat, channel isolation, retries, and notification audit stay unchanged.
- Secrets are absent from runtime config, DB, responses, HTML, and logs.

## Test Translation Strategy

- Map every Python test to a C# test or explicit supersession reason.
- Port business-logic tests first; keep Python tests runnable until equivalent C# suites pass.
- Add serialized JSON golden tests for every endpoint and representative HTML selector tests.
- Run integration/E2E against disposable Postgres 16 and RabbitMQ management containers.

## Unresolved Questions

- None.

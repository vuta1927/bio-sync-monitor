# Frozen Behavioral Contracts

Synthetic fixtures only. They freeze operator-visible and external boundaries for the .NET rewrite.

- `http/routes.json`: route, authentication, naming, timestamp, and content-type contracts.
- `http/representative-responses.json`: status/header/body shapes and server-side clamps.
- `config/runtime-config-defaults.json`: complete secret-free runtime configuration defaults.
- `rabbitmq/queues-response.json`: paginated Management API payload with defensive numeric mapping inputs.
- `alerts/`: representative lifecycle data and exact Vietnamese Telegram wording.
- `ui/required-selectors.json`: six page routes and retained browser assets; detailed DOM authority remains the approved mockup until Razor snapshots are added in Phase 5.

Secrets, real hosts, real queue names, production identifiers, and database URLs are prohibited. `ContractFixtureTests` parses every JSON fixture and scans common credential patterns.

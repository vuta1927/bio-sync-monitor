# Phase 04 — Alert Lifecycle and Delivery Channels

## Context Links

- [Plan](./plan.md) | [Current alert modules](../../app/alerts/)

## Overview

- **Priority:** P1
- **Status:** Complete
- **Effort:** 7h
- Port durable state reconciliation, batching, formatting, retries, Telegram, SMTP, test-send and rate limiting.

## Requirements

- Exact pending/firing/resolved boundaries using injected `TimeProvider`.
- Preserve dedup, event accumulation, grace, repeat, silent resolution and restart behavior.
- Buffer max 500, count threshold 20, live batch window, graceful drain.
- Channels concurrent; partial failure isolated; audit per channel; touch notified when at least one succeeds.
- Retry 1s/3s/9s; Telegram 429 honors `retry_after`; SMTP STARTTLS + HTML/plain + recipients.
- Test sends use unsaved target and 30-second channel cooldown.
- Resolve all runtime-editable channel fields from the current effective config at send/flush time; no constructor-captured stale SMTP values.

## Architecture

- Pure `AlertStateMachine` receives active alerts, evaluation, config and UTC now.
- `NotificationBuffer` separates enqueue/snapshot from `DispatcherWorker` timing.
- `IAlertChannel` hides transport; dispatcher owns generic retry/audit.
- `RateLimiter` remains Telegram-specific.

## Related Files

- **Create:** `Alerts/*.cs`, `Alerts/Channels/*.cs`, alert/channel/dispatcher tests.
- **Reference:** Python alert modules and message fixtures.
- **Delete:** none.

## Implementation Steps

1. Port state machine/rule specs; test every boundary with FakeTimeProvider.
2. Port formatter: escaping, order, Vietnamese wording, Telegram split.
3. Implement buffer, dispatcher, retry/audit/touch semantics.
4. Implement Telegram typed client and MailKit SMTP.
5. Implement token bucket and test sender.
6. Add restart, partial failure, overflow, cancellation and drain tests.

## Todo

- [x] Port state machine and rule specs
- [x] Port formatter and golden messages
- [x] Implement dispatcher/retries/audit
- [x] Implement Telegram and SMTP
- [x] Implement rate limiter/test sender

## Progress Evidence

- Pure logic (`AlertStateMachine`, `RuleSpec`, `MessageFormatter`, `Notification`) ported and verified line-by-line against `app/alerts/state_machine.py`/`rule_spec.py`/`message_formatter.py`: exact pending/firing/resolved boundaries, event accumulation, grace/repeat/silent-resolution, frozen-skip, per-queue `for_minutes` override.
- I/O layer (`NotificationBuffer`, `AlertDispatcher`, `DispatcherWorker`, `TelegramChannel`/`TelegramBotApiClient`, `SmtpChannel`/`MailKitSmtpTransport`, `RateLimiter`, `TestSender`, `AlertLifecycleCoordinator`) ported and verified: buffer max 500 with drop counter, count threshold 20, live batch window, bounded cancellation-safe drain, concurrent per-channel send with failure isolation, per-channel audit rows, touch-notified only on ≥1 success, 1s/3s/9s retry, Telegram 429 `retry_after` honored, SMTP STARTTLS + HTML/plain body, 30s test-send cooldown with unsaved-target support.
- Full DI wiring closed the loop: `PollCoordinator` now calls `AlertLifecycleCoordinator.ReconcileAsync` after every poll cycle; `AlertsRegistrationExtensions` registers the dispatcher, channels, rate limiter and `DispatcherWorker` hosted service; `Program.cs` wires it in. Regression-tested via `CompositionRootSmokeTests.AlertAndPollingObjectGraphResolveWithoutHostedServicesRunning`.
- Fixed a genuine gap during review: Python's one-shot startup reconciliation of never-notified firing alerts (`main.py`'s `firing_unnotified()`) was missing from the C# port — added `AlertLifecycleCoordinator.ReconcileUnnotifiedOnStartupAsync`, wired into `DispatcherWorker.ExecuteAsync` before the tick loop, with 2 new regression tests.
- Fixed a real requirement gap: SMTP/Telegram channels were going to be constructed once as DI singletons with baked host/port/from, which would have made Config-screen SMTP edits require a restart — contradicting this phase's explicit "no constructor-captured stale SMTP values" requirement. `AlertDispatcher` now takes a channel factory rebuilding channels from live `RuntimeConfig` on every flush. Logged as DEV-006 (verified as an improvement over a latent Python bug, not a regression).
- Full verification gate green: locked restore, `dotnet format --verify-no-changes` clean, Release warnings-as-errors build (0/0), unit tests 188/188, integration tests 11/11.
- Deviation ledger and parity manifest updated: DEV-006 added; 53 Phase-4-scoped Python tests moved pending → consolidated (135/229 total consolidated). See [phase-04 code review and parity report](./reports/260815-1416-phase-04-code-review-and-parity.md).

## Success Criteria

- Exact-time lifecycle matches all Python cases.
- Partial failure yields sent/failed audit rows and successful other delivery.
- No real delay/network in unit tests.
- Shutdown drain is bounded and cancellation-safe.

## Risks and Security

- Channel errors never log credentials or full rejected content.
- Encode HTML body and queue/operator data.
- Treat channel targets as sensitive operational metadata.

## Unresolved Questions

- None.

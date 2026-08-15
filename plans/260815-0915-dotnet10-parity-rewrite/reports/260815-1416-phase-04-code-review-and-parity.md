# Phase 04 Code Review + Deviation Ledger + Parity Manifest

Scope: all Alerts/* files (stages 1-3), deviation ledger, parity manifest entries for
`test_alert_state_machine.py`, `test_message_formatter.py`, `test_dispatcher_batching.py`,
`test_rate_limiter.py`, `test_telegram_channel.py`, `test_smtp_channel.py`.

## A. Code review findings

Reviewed every file in `src/BioQueueMonitor/Alerts/**` and its test counterpart against
`app/alerts/**`, cross-checked line-by-line: state machine, rule specs, message formatter,
notification, rate limiter, test sender, dispatcher, Telegram/SMTP channels, buffer,
dispatcher worker, DI wiring.

**Stage 1 (pure logic — `AlertStateMachine`, `RuleSpec`, `MessageFormatter`,
`AlertAnnotationCodec`, `AnnotationsReader`, `Notification`)**: clean, faithful port.
Boundary semantics (pending/firing at exactly `for_seconds`, grace-period resolve at
exactly `grace_cycles * poll_interval`, event accumulation, silent out-of-scope
resolution, per-queue `for_minutes` override, frozen-skips-resolution) all match
`state_machine.py` exactly, including the `pending` alerts never being subject to the
in-scope check (deletion only). No bugs found.

**Stage 2 (I/O — dispatcher, buffer, channels, rate limiter, test sender)**: clean,
faithful port for everything exercised by tests (retry backoffs 1s/3s/9s, Telegram
429/retry_after single-retry, SMTP STARTTLS/HTML-escape/recipient resolution, token
bucket + min-spacing, 30s test-send cooldown, partial-channel-failure isolation,
touch-notified-on-≥1-success). No bugs found in this layer's own logic.

**One genuine gap found and fixed (spans stage 2/3 — wiring, not logic):** Python's
`main.py:107-112` runs a one-shot startup reconciliation — `alert_repo.firing_unnotified()`
— that re-queues any `firing` alert with `last_notified_at IS NULL` (e.g. left behind by a
crash mid-flush) exactly once on process start, so an operator is never silently unpaged by
a restart. The C# `AlertRepository.FiringUnnotifiedAsync` query already existed (added in
an earlier phase for the Data layer) but was never called from anywhere in the Alerts
layer — a real regression versus Python's documented restart-safety contract, not just a
missing nice-to-have. Fixed:
- `IAlertPersistence`/`AlertRepositoryGateway` (`AlertPersistenceGateway.cs`): added
  `FiringUnnotifiedAsync` pass-through.
- `AlertLifecycleCoordinator.cs`: added `ReconcileUnnotifiedOnStartupAsync`, mirroring
  Python's one-shot step.
- `DispatcherWorker.cs`: calls it once at the top of `ExecuteAsync`, before the tick loop
  (also exposed as `internal ReconcileUnnotifiedOnStartupAsync` for deterministic test
  driving, matching the existing `FlushIfDueAsync` pattern).
- Test doubles (`AlertsTestDoubles.cs`) and two new `DispatcherWorkerTests` cases cover
  both the reconciliation happening and the no-op case.

No other bugs found. `dotnet format` clean, build clean (0/0), 188 unit tests (186 + 2 new)
and 11 integration tests all pass after the fix.

## B. Deviation ledger

Added **DEV-006**: Python constructs its single process-lifetime `SmtpChannel` once at
startup (`main.py:84-92`) from `settings.smtp_host/port/from` (env-only `Settings`) even
though `RuntimeConfig.smtp_host/port/from` is a genuine DB-editable field surfaced on the
Config screen (`_config_section_channels.html:49-58`) — confirmed by reading both
`runtime_model.py` and `main.py`: only `smtp_recipients` is re-read live via
`_target_for()`; host/port/from edits on the Config screen are saved and re-rendered but
never reach the running channel without a process restart. This is a latent Python bug,
not a documented feature. Phase 04's plan explicitly requires the port to *not* replicate
this ("no constructor-captured stale SMTP values"), so `AlertDispatcher` takes a
`Func<RuntimeConfig, IReadOnlyDictionary<string, IAlertChannel>>` and
`AlertsRegistrationExtensions.BuildChannels` rebuilds `SmtpChannel` from live
`cfg.SmtpHost/Port/From` on every flush. Recorded as an accepted deliberate deviation
(improvement, not a regression). Flagged one test gap in the ledger entry itself: no
dedicated unit test exercises `BuildChannels` rebuilding SMTP host/port/from specifically
(it's DI-registration-level; `AlertDispatcherTests.LiveChatIdUsedNotStaleConstructionValue`
covers the equivalent Telegram-chat-id pattern at the dispatcher level, and
`CompositionRootSmokeTests` exercises the DI graph resolving but not a live flush).

Checked and rejected as *not* deviations (verified, not just assumed):
- `AlertStateMachine`'s pure-function-returns-mutations design vs. Python's inline
  `repo.insert()`/`repo.update()` calls during the reconcile loop: functionally
  equivalent. Both snapshot `active` once via one `load_active()`/`LoadActiveAsync()` call
  before the loop; both assign real DB ids before the corresponding notification is handed
  to the buffer/list; both have the same partial-failure exposure (an exception partway
  through persisting inserts/updates/deletes leaves earlier writes committed and never
  reaches the notification-enqueue step, in both languages). No behavioral divergence,
  just different code organization (pure-core vs. inline I/O) — not ledger-worthy.

## C. Parity manifest

Restricted to the 6 Phase-04-scoped Python test files as instructed. Read every Python
test function and its C# counterpart side-by-side (not just name-matched) before marking
consolidated — all 53 have a verified 1:1 behavioral counterpart:

| Python source | tests | C# target | evidence |
|---|---|---|---|
| `tests/test_alert_state_machine.py` | 10 | `AlertStateMachineTests` | `tests/BioQueueMonitor.UnitTests/AlertStateMachineTests.cs` |
| `tests/test_message_formatter.py` | 14 | `MessageFormatterTests` | `tests/BioQueueMonitor.UnitTests/MessageFormatterTests.cs` |
| `tests/test_dispatcher_batching.py` | 10 | `AlertDispatcherTests` | `tests/BioQueueMonitor.UnitTests/AlertDispatcherTests.cs` |
| `tests/test_rate_limiter.py` | 4 | `RateLimiterTests` | `tests/BioQueueMonitor.UnitTests/RateLimiterTests.cs` |
| `tests/test_telegram_channel.py` | 7 | `TelegramChannelTests` | `tests/BioQueueMonitor.UnitTests/TelegramChannelTests.cs` |
| `tests/test_smtp_channel.py` | 8 | `SmtpChannelTests` | `tests/BioQueueMonitor.UnitTests/SmtpChannelTests.cs` |

53 entries moved `pending` → `consolidated` via a one-off Python script (same approach as
the phase-03 close-out) — no manual per-entry edits. Manifest totals:
`consolidated` 82 → 135, `pending` 147 → 94 (229 total unchanged). The 94 remaining
`pending` entries belong to Python test files outside this phase's scope (untouched, per
instructions).

## Unresolved questions

- DEV-006's regression coverage for SMTP host/port/from specifically living/rebuilding at
  the DI-registration level (`AlertsRegistrationExtensions.BuildChannels`) is indirect only
  (`CompositionRootSmokeTests` resolves the graph but doesn't drive a live flush with two
  different `RuntimeConfig` snapshots for SMTP host). Not blocking — the pattern is
  identical to the already-tested Telegram chat-id case and the dispatcher-level contract
  is fully covered — but a future phase closing out DI/config-reload integration tests
  could add one.

**Status:** DONE
**Summary:** Reviewed all Phase 4 files against the Python source; found and fixed one
real gap (startup reconciliation of un-notified firing alerts, `FiringUnnotifiedAsync`,
was never wired — added `AlertLifecycleCoordinator.ReconcileUnnotifiedOnStartupAsync` +
`DispatcherWorker` call + 2 new tests). Added DEV-006 to the deviation ledger for the
verified SMTP host/port/from live-vs-stale divergence (deliberate improvement per the
phase plan, not a regression). Moved 53 test entries to `consolidated` in the parity
manifest for all 6 in-scope Python test files via script. Full verification loop green:
build 0/0, format clean, 188 unit tests, 11 integration tests.

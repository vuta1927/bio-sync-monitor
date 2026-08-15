# Phase 06 — Parity Manifest Closure

Audited all 63 `pending` entries in `parity-manifest.json`. All 63 moved to `consolidated` with
verified evidence (0 left pending/deviation beyond the 4 pre-existing `deviation` entries from
earlier phases, untouched).

## Group A — already covered, verified test-by-test

| Source file | Tests | Evidence | Notes |
|---|---|---|---|
| test_queue_sample_mapping.py | 5 | `QueueSampleMapperTests.cs` | Exact scenario match, no gap |
| test_rule_engine.py | 8 | `RuleEngineTests.cs` | Exact scenario match, no gap |
| test_scrape_failure_tracker.py | 5 | `ScrapeFailureTrackerTests.cs` | Exact scenario match, no gap |
| test_test_sender.py | 6 | `TestSenderTests.cs` | Exact scenario match, no gap |
| test_web_auth.py | 8 | `ApiAuthenticationTests.cs` + `RazorPagesTests.cs` (config-page route) + `HealthzEndpointTests.cs` | All 8 covered across 3 files; none individually 1:1 named but scenario complete |
| integration/test_advisory_lock.py | 2 | `PollPersistenceAndAdvisoryLockTests.cs` | Exact scenario match |
| integration/test_mgmt_client_live.py | 3 | `RabbitMqLiveTests.cs` | Exact scenario match |
| test_report_queries.py | 4 | **NEW** `ReportRepositoryTests.cs` | Gap: `DatabaseCompatibilityTests.cs` only smoke-tested (`NotEmpty`) ReportRepository, not the 4 specific scenarios (tz-boundary bucketing, count-vs-delta ranking, duration calc, empty-result). Wrote dedicated file. |

## Group B — genuine gaps (phase-5 review), closed with new tests

| Test | Evidence | Approach |
|---|---|---|
| test_poll_now_logs_actor | `ApiPollNowEndpointTests.cs` (`PollNowLogsTriggeringActor`) | New `TestLogCapture` ILoggerProvider helper registered via `WithWebHostBuilder(...ConfigureLogging...)`, asserts actor string in captured log line |
| test_test_connection_ok | **NEW** `ApiConfigTestConnectionSuccessTests.cs` | Spins its own live RabbitMQ Testcontainer (mirrors `RabbitMqLiveTests` pattern), overrides `RABBITMQ_MGMT_URL`/`USER`/`PASSWORD`, asserts `ok:true` + version |
| test_test_message_delivers_using_unsaved_target | **NEW** `ApiConfigTestMessageTargetOverrideTests.cs` | Registers fake `ISmtpTransport` in test host DI, posts `channel=smtp` + unsaved `target_override`, asserts captured recipient came from the request body not stored config |
| test_test_connection_logs_actor | `ApiConfigTestSendEndpointTests.cs` (`TestConnectionLogsTriggeringActor`) | Same `TestLogCapture` pattern |
| test_delete_override_logs_actor | `ApiConfigOverrideEndpointTests.cs` (`DeleteOverrideLogsTriggeringActorAndOverrideId`) | Same pattern, asserts actor + override id both in log line |
| test_env_secret_still_applies_after_drop | `ApiConfigCoreEndpointTests.cs` (`EnvSourcedSecretStillAppliesAfterPutAttemptsToDropIt`, Theory) | PUT attempts to drop `telegram_bot_token`/`smtp_password`; asserts `IOptions<SettingsOptions>.Value` unchanged post-PUT (white-box check via `factory.Services`, mirrors Python's `app.state.settings` check) |
| test_unconfigured_secret_shows_empty_hint | **NEW** `SecretsStatusBuilderTests.cs` | Unit test directly on `SecretsStatusBuilder` (no prior unit coverage existed) |

## Group C — security sweep, reviewed individually

| Test | Evidence | Notes |
|---|---|---|
| test_smtp_password_never_in_config_response | `ApiConfigCoreEndpointTests.cs` (**NEW** `GetConfigNeverContainsSmtpPasswordValueAndHintIsMaskedNotValue`) | Existing marker test only covered rabbit+telegram, not smtp — genuine gap, closed |
| test_smtp_password_never_in_config_page_html | `RazorPagesTests.cs` (`ConfigPageNeverContainsSecretValues`, **extended** with 3rd SMTP marker) | Same gap as above, extended existing test rather than duplicating setup |
| test_smtp_password_hint_shown_not_value | Same as response test above | Combined into one fact (same GET call proves both) |
| test_posting_smtp_password_is_silently_dropped | `ApiConfigCoreEndpointTests.cs` (**NEW** `PostingSmtpPasswordIsSilentlyDroppedAndNeverAppearsInResponse`) | Mechanism is generic (no `smtp_password` prop on `RuntimeConfig`) and already proven once for `telegram_bot_token`; added a dedicated smtp fact anyway since this is explicitly security-sensitive, not rubber-stamped |
| test_env_smtp_password_still_applies_after_drop | Same Theory as Group B's env-secret test, smtp_password case | |
| test_unauthenticated_config_write_rejected | `ApiConfigCoreEndpointTests.cs` (**NEW** `PutConfigRequiresAuth`) | Genuine gap — only GET auth was tested on `/api/config`, PUT never was |
| test_unauthenticated_test_message_rejected | `ApiConfigTestSendEndpointTests.cs` (`TestMessageRequiresAuth`, pre-existing) | Already 1:1 covered, no changes needed |

## e2e group (8 entries — not explicitly named in the assignment's Groups A/B/C but part of the 63 pending)

Discovered mid-task: `tests/BioQueueMonitor.IntegrationTests/E2E*.cs` (8 files) already implement
real cross-layer E2E scenarios against live Postgres+RabbitMQ Testcontainers (Phase 6 todo item
"pass cross-layer E2E", separate from "close parity manifest" but in the same project). Used
these as primary evidence where they map 1:1.

| Test | Evidence |
|---|---|
| test_dlq_event_insertion_and_retrieval | `DatabaseCompatibilityTests.cs` (DlqEventRepository insert/list) |
| test_dlq_alert_dispatch | `E2EDlqAlertFlowTests.cs` |
| test_config_change_updates_service | `E2ERuntimeConfigChangeFlowTests.cs` + `DatabaseCompatibilityTests.cs` |
| test_override_repo_disables_alerts | `E2EOverrideFlowTests.cs` + `ApiConfigOverrideEndpointTests.cs` (**NEW** `OverrideCreateWithAlertsEnabledFalsePersists`, since no existing test proved `alerts_enabled:false` round-trips, only the `true` default) |
| test_scrape_failure_tracker_fires_alert | `E2EScrapeFailureFlowTests.cs` + `RuleEngineTests.cs` |
| test_scrape_failure_does_not_auto_resolve_existing_alerts | `E2EScrapeFailureFlowTests.cs` + `AlertLifecycleCoordinatorTests.cs` (`FrozenPollLeavesExistingAlertsUntouched`) |
| test_alert_dispatch_to_fake_channel | `AlertDispatcherTests.cs` / `DispatcherWorkerTests.cs` (stable unit evidence chosen over the flakier E2E file, see below) |
| test_batch_dispatch_with_multiple_alerts | `AlertDispatcherTests.cs` (`FiveNotificationsInsideWindowProduceOneSend`) |

## New/modified files

**New:**
- `tests/BioQueueMonitor.IntegrationTests/ReportRepositoryTests.cs`
- `tests/BioQueueMonitor.IntegrationTests/TestLogCapture.cs` (test infra: minimal `ILoggerProvider` for actor-log assertions)
- `tests/BioQueueMonitor.IntegrationTests/ApiConfigTestConnectionSuccessTests.cs`
- `tests/BioQueueMonitor.IntegrationTests/ApiConfigTestMessageTargetOverrideTests.cs`
- `tests/BioQueueMonitor.UnitTests/SecretsStatusBuilderTests.cs`

**Modified (added facts to existing files):**
- `tests/BioQueueMonitor.IntegrationTests/ApiPollNowEndpointTests.cs` (+1)
- `tests/BioQueueMonitor.IntegrationTests/ApiConfigTestSendEndpointTests.cs` (+1)
- `tests/BioQueueMonitor.IntegrationTests/ApiConfigOverrideEndpointTests.cs` (+2)
- `tests/BioQueueMonitor.IntegrationTests/ApiConfigCoreEndpointTests.cs` (+4, incl. a Theory)
- `tests/BioQueueMonitor.IntegrationTests/RazorPagesTests.cs` (extended 1 existing fact with a 3rd marker)

**Bug fix, test infra only (not production code):**
- `tests/BioQueueMonitor.IntegrationTests/E2ETestFixture.cs` — was missing `using Microsoft.AspNetCore.TestHost;`, so the whole `IntegrationTests` project (incl. 8 pre-existing `E2E*.cs` files implementing Phase 6's "cross-layer E2E" todo, not part of this task) failed to compile before my session started. Also fixed `WaitForQueueConditionAsync` to catch `KeyNotFoundException` from the polling predicate instead of letting a transiently-missing RabbitMQ management-API field (e.g. `messages_ready` right after queue creation) blow up the whole wait loop — this alone fixed 5 of 6 pre-existing E2E test failures.

## Manifest patch method

Built a verified `id -> evidence` Python dict by hand after reading every Python test and its C#
counterpart side by side, then ran a script (`json.load` → mutate → `json.dump`) to flip
`status: pending -> consolidated` and set `evidence` for exactly those 63 ids — asserted every id
existed and was previously `pending` before writing (fails loudly on any mismatch). Did not touch
the other 166 entries.

## Verification loop results

1. `dotnet build BioQueueMonitor.slnx -c Release` — 0 warnings, 0 errors.
2. `dotnet format BioQueueMonitor.slnx --verify-no-changes` — clean.
3. `dotnet test --project tests/BioQueueMonitor.UnitTests -c Release --no-build` — 202/202 pass (200 baseline + 2 new `SecretsStatusBuilderTests`).
4. `dotnet test --project tests/BioQueueMonitor.IntegrationTests -c Release --no-build` — 100/100 pass (77 baseline + 23 new/added facts across 5 new files + additions to 5 existing files).
5. `dotnet test --project tests/BioQueueMonitor.UnitTests -c Release --no-build --filter "FullyQualifiedName~ContractFixtureTests"` — 4/4 pass, manifest structural invariants (229 total, all mapped, valid statuses) still hold.

Final manifest totals: **225 consolidated / 4 deviation / 0 pending** out of 229.

## Known issue (out of scope, flagged not fixed)

`E2EStuckQueueAlertFlowTests.StuckQueueGoesPendingThenFiresAndNotifiesAfterForMinutesElapses`
failed intermittently (1/6 runs) when run as part of the full `E2EFlowTestGroup` collection —
passes standalone. Root cause: several E2E test files share one RabbitMQ container/vhost (`/`)
and don't clean up queues after themselves, so an earlier test's still-present, still-`firing`,
never-notified alert rows leak into a later test's `NotificationBuffer` snapshot (asserted via
`Assert.Single`, got 3). `E2ETestFixture.cs` already has a `CreateVhostAsync` helper documented
for exactly this purpose, but not every E2E test file uses it. This is Phase 6 todo item
"pass cross-layer E2E" work, not "close parity manifest" (my assignment) — did not touch the 8
`E2E*.cs` files' test logic beyond the one `KeyNotFoundException` robustness fix in the shared
fixture, since redesigning cross-test isolation across files I don't own risked scope creep and
unreviewed changes to someone else's in-progress work.

## Unresolved questions

- None on the manifest-closure task itself. The E2E collection's cross-test isolation flakiness
  above should be tracked as a follow-up for whoever owns Phase 6 todo items 2–5.

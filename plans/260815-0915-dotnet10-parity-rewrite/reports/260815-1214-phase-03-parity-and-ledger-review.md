# Phase 3 Review: RabbitMQ Live Tests, Poll Persistence/Advisory Lock Tests, Deviation Ledger, Parity Manifest

Scope: `tests/BioQueueMonitor.IntegrationTests/RabbitMqLiveTests.cs`,
`tests/BioQueueMonitor.IntegrationTests/PollPersistenceAndAdvisoryLockTests.cs`,
`plans/260815-0915-dotnet10-parity-rewrite/deviation-ledger.md`,
`plans/260815-0915-dotnet10-parity-rewrite/parity-manifest.json` (Phase-3 subset only).

## A. Code review

### RabbitMqLiveTests.cs
No correctness issues. `RabbitMqLiveTestGroup` CA1711 rename is clean, xUnit collection-fixture wiring correct, container wait strategy sound, `HandlesDlqQueue` correctly composes the live management client output through the real `QueueSelector` to prove end-to-end DLQ flagging against a live broker. No edge case gaps found in this file within its stated scope (parses real API responses).

### PollPersistenceAndAdvisoryLockTests.cs
- `AdvisoryLockSecondHolderCannotAcquireUntilFirstReleases` and `AdvisoryLockReacquireBySameHolderRemainsTrueWhileSessionOpen`: sound. Correctly model two separate app instances (separate `NpgsqlDataSource`/connection) vs. same-holder reentrancy, matching the Python comment about session-level reentrant advisory locks (`app/poller/poll_service.py:99-102`).
- `PersistSuccessCommitsSnapshotsStateAndPollRunTogether`: sound, genuinely proves the three tables (`queue_snapshots`, `queue_state`, `poll_runs`) commit together on success.
- **`PersistSuccessCancelledBeforeCommitLeavesNoPartialRows` — test-soundness issue (Medium/High).** The token passed to `PersistSuccessAsync` is cancelled *before* the call starts (`preCancelled.CancelAsync()` then immediately invoke). `PollPersistence.PersistSuccessAsync`'s first statement is `await dataSource.OpenConnectionAsync(cancellationToken)`, and Npgsql's async APIs check the token up front, so this call almost certainly throws `OperationCanceledException` before a connection or transaction is ever opened — the transaction/rollback code path in `PersistSuccessAsync` (lines 20-42) is never actually exercised. The test does correctly prove "if the token is already cancelled, no writes happen," but that is a much weaker claim than "an in-flight transaction rolls back cleanly on cancellation," which is what the test name and the task's stated intent ("rollback safety") imply. A stronger version would cancel the token from inside the `elapsedMilliseconds` callback (called after the batch insert executes but before the final `poll_runs` insert/commit) so the transaction has real uncommitted work at cancellation time, then assert zero rows across all three tables. Recommend strengthening this test in a follow-up; not blocking given the two lock tests and the "commits together" test already cover the transaction's happy path.
- No other issues: schema assumptions (`ok` column, table names) match `PollRunRepository`/`SnapshotRepository`/`QueueStateRepository`; `internal` visibility to the integration-test assembly is already granted via `AssemblyInfo.cs`.

No code changes were made to production or test files (out of scope per task instructions).

## B. Deviation ledger

Verified both claims in `plan.md`'s "In Progress" section against actual code before writing rows:

- **DEV-004** (manual poll trigger): confirmed Python `PollService.trigger_manual` (`app/poller/poll_service.py:169-174`) runs on cached config and only checks the local `_single_flight` lock — no advisory lock. Confirmed C# `PollCoordinator.TriggerManualAsync` (`PollCoordinator.cs:30-45`) routes through `RunOwnedAsync`, which reloads config and requires the same `IAdvisoryLock` as `RunScheduledAsync`. Row added, regression test referenced: `PollCoordinatorTests`.
- **DEV-005** (atomic persistence): confirmed Python `_fetch_and_persist` (`app/poller/poll_service.py:176-196`) does three separate sequential awaited writes with no shared transaction. Confirmed C# `PollPersistence.PersistSuccessAsync` wraps snapshot insert + state upsert (batched) + poll-run insert in one `NpgsqlTransaction`, committed once. Row added, regression tests referenced: the two new `PersistSuccessCancelledBeforeCommitLeavesNoPartialRows` / `PersistSuccessCommitsSnapshotsStateAndPollRunTogether` tests (with the caveat above about the cancelled-before-commit test's actual coverage strength).

Both rows added as DEV-004/DEV-005 following the existing table format exactly.

## C. Parity manifest

Hand-read all 44 in-scope Python tests across the 7 Phase-3 files and matched each to its C# counterpart by comparing assertions and scenario coverage. All 44 had genuine 1:1 behavioral counterparts — none were left `pending`, no guesses were made.

| Python source | In-scope count | Moved to consolidated | C# evidence file |
|---|---|---|---|
| tests/test_queue_filter.py | 5 | 5 | QueueSelectorTests.cs |
| tests/test_mgmt_client.py | 7 | 7 | RabbitMqManagementClientTests.cs |
| tests/test_no_consumer_rule.py | 7 | 7 | NoConsumerRuleTests.cs |
| tests/test_high_backlog_rule.py | 4 | 4 | HighBacklogRuleTests.cs |
| tests/test_dlq_growth_rule.py | 10 | 10 | DlqGrowthRuleTests.cs |
| tests/test_override_resolver.py | 8 | 8 | OverrideResolverTests.cs |
| tests/test_poll_service.py | 3 | 3 | PollCycleTests.cs |
| **Total** | **44** | **44** | |

Applied mechanically via a one-off Python script (not left in the repo) that matched `source` prefix, then set `status: "consolidated"`, `target` to the C# test class FQN, and `evidence` to the C# file path — following the exact pattern already used for the `test_config_service.py`/`test_config.py` entries. `schema_version` and `generated_from_commit` untouched. No entries outside the 7 named files were touched (alert/dispatcher/config files remain untouched, out of Phase-3 scope). Manifest totals: 229 tests, 82 `consolidated` (38 pre-existing + 44 new), 147 still `pending` (out of scope for this task — Phases 4-6 material: alerts, dispatcher, API, dashboard, plus remaining Phase-3-adjacent files not in the 7-file scope list).

Note: `test_poll_service.py`'s three scenarios map to `PollCycleTests.cs` (not `PollCoordinatorTests.cs`) — the Python `PollService.poll_once` corresponds to the C# `PollCycle.ExecuteAsync`, which is the unit under test that actually does fetch→filter→persist→rule-evaluate; `PollCoordinator` is the C#-only concurrency wrapper (single-flight + advisory lock) that has no direct Python test-file counterpart in this scope (it's exercised by DEV-004's `PollCoordinatorTests`, not by a ported Python test).

## Unresolved questions / gaps

- Whether to also strengthen `PersistSuccessCancelledBeforeCommitLeavesNoPartialRows` to cancel mid-transaction (see finding above) — left as a recommendation, not applied, since it requires a test-file edit outside this review's mandate to just review/report.
- 147 manifest entries remain `pending`; all are outside the 7-file Phase-3 scope given for this task (alert state machine, dispatcher, config, API/report/dashboard-related Python test files) and were intentionally not touched.

**Status:** DONE_WITH_CONCERNS
**Summary:** Reviewed the two new integration-test files (advisory lock + poll persistence + renamed RabbitMQ collection fixture) — one test-soundness gap found: `PersistSuccessCancelledBeforeCommitLeavesNoPartialRows` cancels before the connection ever opens, so it doesn't actually exercise mid-transaction rollback, only pre-flight cancellation (not blocking, flagged for follow-up). Added DEV-004 and DEV-005 to the deviation ledger after verifying both claims against `PollCoordinator.cs`/`PollPersistence.cs` and the Python `poll_service.py` original. Moved all 44 in-scope parity-manifest entries (queue_filter, mgmt_client, no_consumer_rule, high_backlog_rule, dlq_growth_rule, override_resolver, poll_service) from `pending` to `consolidated` with verified C# evidence; 147 out-of-scope entries remain `pending` as expected.

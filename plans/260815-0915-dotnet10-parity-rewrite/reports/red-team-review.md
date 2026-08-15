# Red-Team Review

## Summary

Plan reviewed adversarially for migration safety, contract ambiguity, test gaps, data loss, and cutover hazards. Three defects corrected; remaining risks have explicit gates.

## Findings and Resolutions

| Severity | Finding | Resolution |
|---|---|---|
| Critical | Phase 7 said delete Python `tests/`, which could delete nested C# test projects | Narrowed deletion to Python `.py` files/fixtures; explicitly preserve C# test projects |
| High | “Port current behavior” could preserve implementation bugs that violate approved requirements | Added behavior authority order and deviation ledger with cross-language regression tests |
| High | Current implementation branch/base was ambiguous; starting from main loses phase-6 reference | Phase 1 now branches from complete commit `59454ed`; PR #1 stays unmerged until superseded |
| Medium | SMTP runtime-editable values can be accidentally captured at startup | Phase 4 requires effective-config resolution at send/flush time |
| Low | Inventory undercounted JSON/config endpoints | Corrected 17 to 18 |

## Challenged Decisions

- **Dapper vs EF Core:** Dapper stands. Existing raw SQL and schema compatibility dominate; EF adds migration risk.
- **Razor vs Blazor:** Razor stands. Existing JS/CSS and DOM contract make Blazor scope expansion.
- **Seven sequential phases:** stands. Parallel implementation would create contract churn across shared domain/config types. Tests are ported continuously, limiting big-bang risk.
- **Delete Python before production:** only after phase-6 evidence archive. Git history plus archived contracts preserve diagnosis path.
- **No dual-run:** stands. Same DB, config writes, and alert side effects make shadow execution unsafe unless a future read-only mode is designed.

## Residual Risks

- 229-to-C# count is not a quality metric by itself. Manifest must map behavior, including consolidated parameterized tests.
- Golden response tests can become brittle. Limit them to external contracts; avoid internal object snapshots.
- Testcontainers startup time may exceed CI target. Optimize image caching/job split, never skip real-infra tests.
- Production cutover and real Telegram/SMTP verification require operator access and remain phase-7 manual gates.

## Recommendation

Proceed. Do not start phase 2 until phase-1 contract inventory, deviation ledger, and branch base are reviewed.

## Unresolved Questions

- None blocking implementation planning.

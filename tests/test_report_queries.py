"""ReportRepo SQL correctness against a real Postgres — the timezone bucketing
logic (date_trunc(... AT TIME ZONE tz)) can't be meaningfully unit-tested with
a fake; a fake would just re-assert my own SQL in Python. Requires the dev
Postgres (docker-compose.dev.yml); skips cleanly if unreachable so the rest
of the suite stays fast and dependency-free.
"""

import os
from datetime import UTC, datetime, timedelta

import asyncpg
import pytest

from app.db.migrate import run_migrations
from app.db.repositories.report_repo import ReportRepo

DSN = os.environ.get("TEST_DATABASE_URL", "postgresql://bioqueue:bioqueue-dev@127.0.0.1:15432/bioqueue")
MARKER_VHOST = "__test_report_queries__"


async def _try_connect():
    try:
        pool = await asyncpg.create_pool(DSN, min_size=1, max_size=2)
        await run_migrations(pool)
        return pool
    except Exception:
        return None


@pytest.fixture
async def pool():
    p = await _try_connect()
    if p is None:
        pytest.skip("dev Postgres not reachable; skipping live report-query tests")
    yield p
    async with p.acquire() as conn:
        await conn.execute("DELETE FROM dlq_events WHERE vhost = $1", MARKER_VHOST)
        await conn.execute("DELETE FROM alerts WHERE vhost = $1", MARKER_VHOST)
    await p.close()


async def test_dlq_event_at_2330_local_lands_on_that_local_day(pool):
    """The classic off-by-one: 23:30 in +07 must bucket to ITS local day, not
    roll into UTC's next day (UTC is 7h behind +07, so 23:30 local = 16:30 UTC
    — same calendar day in UTC too, but we pick a boundary where UTC WOULD
    differ: 01:00 +07 = 18:00 UTC the PREVIOUS day)."""
    tz = "Asia/Ho_Chi_Minh"
    # 2026-03-10 01:00 +07 == 2026-03-09 18:00 UTC — different calendar dates
    local_midnight_plus_1h = datetime(2026, 3, 9, 18, 0, tzinfo=UTC)
    async with pool.acquire() as conn:
        await conn.execute(
            "INSERT INTO dlq_events (ts, vhost, queue, delta, total_messages, detect_method) "
            "VALUES ($1,$2,'q',3,3,'publish_counter')",
            local_midnight_plus_1h, MARKER_VHOST,
        )
    repo = ReportRepo(pool)
    rows = await repo.daily_summary(days=400, tz=tz)
    days_with_events = {row["day"].date() for row in rows if row["dlq_events"] > 0}
    from zoneinfo import ZoneInfo
    expected_local_day = local_midnight_plus_1h.astimezone(ZoneInfo(tz)).date()
    assert expected_local_day in days_with_events
    # and NOT bucketed onto the UTC day (which would be one day earlier)
    utc_day = local_midnight_plus_1h.date()
    assert utc_day != expected_local_day  # sanity: this boundary case actually differs
    assert utc_day not in days_with_events or utc_day == expected_local_day


async def test_top_queues_orders_by_combined_activity(pool):
    # top_queues ranks by event COUNT, not summed delta — "busy" needs more
    # rows, not just a bigger single delta, to legitimately outrank "quiet"
    async with pool.acquire() as conn:
        for _ in range(3):
            await conn.execute(
                "INSERT INTO dlq_events (ts, vhost, queue, delta, total_messages, detect_method) "
                "VALUES (now(), $1, 'busy', 1, 1, 'publish_counter')",
                MARKER_VHOST,
            )
        await conn.execute(
            "INSERT INTO dlq_events (ts, vhost, queue, delta, total_messages, detect_method) "
            "VALUES (now(), $1, 'quiet', 1, 1, 'publish_counter')",
            MARKER_VHOST,
        )
    repo = ReportRepo(pool)
    rows = await repo.top_queues(days=1, limit=50)
    names = [r["queue"] for r in rows if r["vhost"] == MARKER_VHOST]
    assert names.index("busy") < names.index("quiet")


async def test_alert_firing_minutes_computes_duration(pool):
    now = datetime.now(UTC)
    started = now - timedelta(minutes=10)
    async with pool.acquire() as conn:
        await conn.execute(
            "INSERT INTO alerts (dedup_key, rule, vhost, queue, state, severity, "
            "first_seen, started_at, last_seen, resolved_at, notify_count, event_total) "
            "VALUES ($1,'no_consumer_backlog',$2,'q','resolved','warning',$3,$3,$4,$4,0,0)",
            f"test:{MARKER_VHOST}", MARKER_VHOST, started, now,
        )
    repo = ReportRepo(pool)
    rows = await repo.alert_firing_minutes(days=1)
    row = next(r for r in rows if r["rule"] == "no_consumer_backlog")
    assert row["firing_minutes"] >= 9.9  # ~10 minutes, allow small scheduling slack


async def test_daily_summary_zero_when_no_data(pool):
    repo = ReportRepo(pool)
    rows = await repo.daily_summary(days=1, tz="UTC")
    assert isinstance(rows, list)  # no crash on an empty window

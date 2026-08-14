"""Integration tests: advisory lock prevents concurrent polling."""

import asyncio

import pytest

from app.poller.poll_service import ADVISORY_LOCK_ID


@pytest.mark.integration
async def test_advisory_lock_blocks_second_instance(db_pool):
    """Two concurrent attempts to acquire the advisory lock should succeed only once."""
    lock_acquired_by = []

    async def try_acquire_lock(conn_id: int):
        """Attempt to acquire advisory lock, record if successful."""
        async with db_pool.acquire() as conn:
            # pg_try_advisory_lock returns true if lock acquired, false if held by another
            acquired = await conn.fetchval(f"SELECT pg_try_advisory_lock({ADVISORY_LOCK_ID})")
            if acquired:
                lock_acquired_by.append(conn_id)
                # Hold lock for a moment to ensure second attempt sees it held
                await asyncio.sleep(0.1)
                await conn.execute(f"SELECT pg_advisory_unlock({ADVISORY_LOCK_ID})")

    # Start two concurrent lock attempts
    await asyncio.gather(
        try_acquire_lock(1),
        try_acquire_lock(2),
    )

    # Exactly one should have acquired the lock
    assert len(lock_acquired_by) == 1, f"Expected 1 lock acquisition, got {len(lock_acquired_by)}"


@pytest.mark.integration
async def test_advisory_lock_sequential_acquire(db_pool):
    """Advisory lock should be acquirable sequentially by different connections."""
    async def acquire_and_hold(conn_id: int, results: list):
        async with db_pool.acquire() as conn:
            acquired = await conn.fetchval(f"SELECT pg_try_advisory_lock({ADVISORY_LOCK_ID})")
            if acquired:
                results.append(conn_id)
                await asyncio.sleep(0.05)
                await conn.execute(f"SELECT pg_advisory_unlock({ADVISORY_LOCK_ID})")

    results = []
    # Sequential calls should both succeed
    await acquire_and_hold(1, results)
    await acquire_and_hold(2, results)

    assert len(results) == 2, f"Both sequential attempts should acquire lock, got {len(results)}"
    assert 1 in results and 2 in results

"""Integration test fixtures: DB pool, RabbitMQ client, migrations, cleanup."""

from collections.abc import AsyncGenerator

import asyncpg
import httpx
import pytest

from app.db.migrate import run_migrations
from app.rabbitmq.mgmt_client import RabbitMgmtClient

# Connection strings for test services (docker-compose.test.yml uses same ports as dev)
TEST_DATABASE_URL = "postgresql://bioqueue:bioqueue-dev@127.0.0.1:15432/bioqueue"
TEST_RABBITMQ_MGMT_URL = "http://localhost:15672"
TEST_RABBITMQ_USER = "guest"
TEST_RABBITMQ_PASSWORD = "guest"


@pytest.fixture
async def db_pool() -> AsyncGenerator[asyncpg.Pool, None]:
    """Per-test database pool: migrations applied (idempotent), tables truncated.

    Migrations run here — inside the fixture, not a pytest_configure hook — so a
    connection to the test Postgres is only attempted by tests that actually
    request db_pool. A pytest_configure hook fires for EVERY pytest invocation
    during collection (pytest imports every conftest.py under testpaths before
    marker filtering applies), which broke unit-only runs (`-m "not integration
    and not e2e"`) with no docker services up.
    """
    pool = await asyncpg.create_pool(TEST_DATABASE_URL, min_size=1, max_size=5)
    await run_migrations(pool)

    # Truncate all app tables to start fresh
    async with pool.acquire() as conn:
        await conn.execute("""
            TRUNCATE TABLE alert_notifications, alerts, dlq_events, queue_state,
                           queue_snapshots, app_config, queue_rule_overrides, poll_runs
            RESTART IDENTITY CASCADE;
        """)

    yield pool

    # Cleanup: close pool
    await pool.close()


@pytest.fixture
async def rabbitmq_client() -> AsyncGenerator[RabbitMgmtClient, None]:
    """RabbitMQ Management API client for integration tests."""
    client = RabbitMgmtClient(
        base_url=TEST_RABBITMQ_MGMT_URL,
        user=TEST_RABBITMQ_USER,
        password=TEST_RABBITMQ_PASSWORD,
        timeout_seconds=10,
    )
    yield client
    await client.aclose()


@pytest.fixture
async def rabbitmq_http_client() -> AsyncGenerator[httpx.AsyncClient, None]:
    """Direct HTTP client for RabbitMQ Management API (for declaring/deleting test queues)."""
    async with httpx.AsyncClient(
        auth=(TEST_RABBITMQ_USER, TEST_RABBITMQ_PASSWORD),
        timeout=10,
    ) as client:
        yield client


@pytest.fixture
def env_test_settings(monkeypatch):
    """Set environment variables for test services."""
    monkeypatch.setenv("DATABASE_URL", TEST_DATABASE_URL)
    monkeypatch.setenv("RABBITMQ_MGMT_URL", TEST_RABBITMQ_MGMT_URL)
    monkeypatch.setenv("RABBITMQ_USER", TEST_RABBITMQ_USER)
    monkeypatch.setenv("RABBITMQ_PASSWORD", TEST_RABBITMQ_PASSWORD)
    monkeypatch.setenv("APP_ENV", "test")
    # Clear any cached settings
    from app.config import get_settings
    get_settings.cache_clear()

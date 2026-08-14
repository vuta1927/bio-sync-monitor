"""Integration tests: migrations apply cleanly and are idempotent."""

import pytest

from app.db.migrate import run_migrations


@pytest.mark.integration
async def test_migrations_apply_cleanly(db_pool):
    """Migrations should apply without error on a fresh database."""
    # db_pool fixture already runs migrations in setup
    # Verify schema_migrations table exists
    tables = await db_pool.fetch("""
        SELECT table_name FROM information_schema.tables
        WHERE table_schema = 'public'
        ORDER BY table_name;
    """)
    table_names = {row["table_name"] for row in tables}

    # Expected tables from all 5 migrations
    expected = {
        "schema_migrations",
        "queue_snapshots",
        "queue_state",
        "app_config",
        "queue_rule_overrides",
        "dlq_events",
        "alerts",
        "alert_notifications",
    }
    assert expected.issubset(table_names), f"Missing tables: {expected - table_names}"


@pytest.mark.integration
async def test_migrations_are_idempotent(db_pool):
    """Running migrations twice should apply zero new migrations the second time."""
    # First run (already done in fixture setup)
    applied_first = await run_migrations(db_pool)
    assert len(applied_first) == 0, "Migrations already applied in fixture setup"

    # Second run (should be no-op)
    applied_second = await run_migrations(db_pool)
    assert len(applied_second) == 0, "Second run should apply zero migrations"

    # Verify schema_migrations still has exactly 5 rows
    migration_count = await db_pool.fetchval("SELECT COUNT(*) FROM schema_migrations")
    assert migration_count == 5, f"Expected 5 migration rows, got {migration_count}"


@pytest.mark.integration
async def test_schema_migrations_table_has_one_row_per_migration(db_pool):
    """Each migration file should have exactly one row in schema_migrations."""
    rows = await db_pool.fetch("""
        SELECT version, applied_at FROM schema_migrations ORDER BY version
    """)

    assert len(rows) == 5, f"Expected 5 migration rows, got {len(rows)}"

    expected_versions = {
        "001-init-queue-tables.sql",
        "002-runtime-config.sql",
        "003-dlq-events.sql",
        "004-alerts.sql",
        "005-report-indexes.sql",
    }
    actual_versions = {row["version"] for row in rows}
    assert actual_versions == expected_versions, f"Unexpected migrations: {actual_versions}"

    # All applied_at timestamps should be recent (not NULL)
    for row in rows:
        assert row["applied_at"] is not None, f"Migration {row['version']} has no applied_at"

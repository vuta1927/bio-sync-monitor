"""E2E test: runtime config changes affect behavior without restart."""


import pytest

from app.config.config_service import ConfigService
from app.db.repositories.override_repo import OverrideRepo


@pytest.mark.e2e
async def test_config_change_updates_service(db_pool, e2e_config_service: ConfigService):
    """E2E: ConfigService reflects changes from database."""
    initial = e2e_config_service.get()

    # Change config
    await e2e_config_service.save(
        {"poll_interval_seconds": 99},
        "e2e_test",
        expected_version=initial.version,
    )

    # Reload and verify change is reflected
    await e2e_config_service.reload()
    updated = e2e_config_service.get()
    assert updated.runtime.poll_interval_seconds == 99
    assert updated.version > initial.version


@pytest.mark.e2e
async def test_override_repo_disables_alerts(db_pool):
    """E2E: queue overrides can disable alerts for specific queues."""
    override_repo = OverrideRepo(db_pool)

    # Create disable override
    override_id = await override_repo.upsert(
        override_id=None,
        vhost="/",
        queue_pattern="test.*",
        rule=None,
        alerts_enabled=False,
        params={},
        note="test disable",
        updated_by="e2e_test",
    )
    assert override_id is not None

    # Retrieve and verify
    all_overrides = await override_repo.list_all()
    test_override = next((o for o in all_overrides if o["id"] == override_id), None)
    assert test_override is not None
    assert test_override["alerts_enabled"] is False

"""Integration tests: config save/load roundtrip persists changes to Postgres."""

import pytest

from app.config.config_service import ConfigService
from app.db.repositories.config_repo import ConfigRepo
from tests.conftest import make_settings


@pytest.mark.integration
async def test_config_roundtrip_save_and_reload(db_pool, env_test_settings):
    """ConfigService should persist and reload config changes correctly."""
    config_repo = ConfigRepo(db_pool)
    settings = make_settings()
    config_service = ConfigService(config_repo, settings)

    # Seed initial config
    await config_service.seed_if_absent()
    # Reload to pick up the seeded config from DB
    await config_service.reload()

    # Verify initial state (get() is sync, not async)
    initial = config_service.get()
    assert initial.runtime is not None

    # Modify and save
    new_data = {
        "poll_interval_seconds": 45,
        "telegram_enabled": True,
        "telegram_chat_id": "new_chat_id",
        "alert_batch_window_seconds": 120,
    }
    updated = await config_service.save(new_data, "test", expected_version=initial.version)

    assert updated.version == initial.version + 1
    assert updated.runtime.poll_interval_seconds == 45
    assert updated.runtime.alert_batch_window_seconds == 120
    assert updated.runtime.telegram_chat_id == "new_chat_id"

    # Reload and verify persistence
    await config_service.reload()
    reloaded = config_service.get()
    assert reloaded.runtime.poll_interval_seconds == 45
    assert reloaded.runtime.alert_batch_window_seconds == 120


@pytest.mark.integration
async def test_config_partial_update_preserves_unmodified_fields(db_pool, env_test_settings):
    """Saving a subset of config fields should preserve other fields."""
    config_repo = ConfigRepo(db_pool)
    settings = make_settings()
    config_service = ConfigService(config_repo, settings)

    await config_service.seed_if_absent()
    await config_service.reload()  # Load seeded config from DB
    initial = config_service.get()

    # Save only one field
    await config_service.save(
        {"poll_interval_seconds": 99},
        "test",
        expected_version=initial.version,
    )

    # Reload and verify: poll_interval changed, others preserved
    await config_service.reload()
    reloaded = config_service.get()
    assert reloaded.runtime.poll_interval_seconds == 99
    # Other fields should retain their defaults or previous values
    assert reloaded.runtime.alert_batch_window_seconds == initial.runtime.alert_batch_window_seconds

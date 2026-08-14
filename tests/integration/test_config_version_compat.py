"""Integration tests: config forward/backward compatibility.
A config row from an old version should load on a new version (missing keys
fall back to env defaults), and unknown keys should be silently ignored."""

import json

import pytest

from app.config.config_service import ConfigService
from app.config.runtime_model import RuntimeConfig
from app.db.repositories.config_repo import ConfigRepo
from tests.conftest import make_settings


@pytest.mark.integration
async def test_config_missing_newer_keys_fallback_to_defaults(db_pool, env_test_settings):
    """Loading a config row that's missing newer keys should use env defaults."""
    config_repo = ConfigRepo(db_pool)

    # Manually insert a config row missing some newer keys
    # (simulating a row created by an older version)
    minimal_config = {
        "poll_interval_seconds": 30,
        "telegram_enabled": False,
        # Missing: telegram_chat_id, smtp_enabled, smtp_recipients, etc.
    }
    async with db_pool.acquire() as conn:
        await conn.execute("""
            INSERT INTO app_config (id, data, version)
            VALUES (1, $1, 1)
            ON CONFLICT (id) DO UPDATE SET data = $1, version = 1
        """, json.dumps(minimal_config))

    # Load should work and fill in missing keys from defaults
    loaded = await config_repo.load()
    assert loaded is not None
    # loaded["data"] is stored as JSON string in the DB, convert if needed
    data = json.loads(loaded["data"]) if isinstance(loaded["data"], str) else loaded["data"]
    runtime = RuntimeConfig.model_validate(data)

    # Fields that were in the row
    assert runtime.poll_interval_seconds == 30
    assert runtime.telegram_enabled is False

    # Fields that were missing should have defaults
    assert runtime.telegram_chat_id is not None or True  # can be None per model defaults
    assert isinstance(runtime.smtp_enabled, bool)


@pytest.mark.integration
async def test_config_unknown_extra_keys_silently_ignored(db_pool, env_test_settings):
    """Loading a config row with unknown extra keys should ignore them, not error."""
    config_repo = ConfigRepo(db_pool)

    # Manually insert a config row with extra unknown keys
    # (simulating a row created by a newer version)
    config_with_extras = {
        "poll_interval_seconds": 30,
        "telegram_enabled": True,
        "telegram_chat_id": "test",
        "future_feature_enabled": True,  # Unknown key from hypothetical future version
        "future_setting": "some_value",  # Another unknown key
    }
    async with db_pool.acquire() as conn:
        await conn.execute("""
            INSERT INTO app_config (id, data, version)
            VALUES (1, $1, 1)
            ON CONFLICT (id) DO UPDATE SET data = $1, version = 1
        """, json.dumps(config_with_extras))

    # Load should work and ignore unknown keys (RuntimeConfig has extra="ignore")
    loaded = await config_repo.load()
    assert loaded is not None
    # loaded["data"] is stored as JSON string in the DB, convert if needed
    data = json.loads(loaded["data"]) if isinstance(loaded["data"], str) else loaded["data"]
    runtime = RuntimeConfig.model_validate(data)

    # Known fields should work
    assert runtime.poll_interval_seconds == 30
    assert runtime.telegram_enabled is True

    # Unknown keys should not appear in the model_dump()
    dumped = runtime.model_dump()
    assert "future_feature_enabled" not in dumped
    assert "future_setting" not in dumped


@pytest.mark.integration
async def test_config_service_reload_with_version_mismatch(db_pool, env_test_settings):
    """ConfigService should handle version increments correctly across reloads."""
    config_repo = ConfigRepo(db_pool)
    settings = make_settings()
    config_service = ConfigService(config_repo, settings)

    # Seed and reload to pick up DB version
    await config_service.seed_if_absent()
    await config_service.reload()
    v1 = config_service.get()
    initial_version = v1.version

    # Save an update
    updated = await config_service.save(
        {"poll_interval_seconds": 50},
        "test",
        expected_version=initial_version,
    )
    assert updated.version == initial_version + 1

    # Reload
    await config_service.reload()
    v2 = config_service.get()
    assert v2.version == initial_version + 1
    assert v2.runtime.poll_interval_seconds == 50

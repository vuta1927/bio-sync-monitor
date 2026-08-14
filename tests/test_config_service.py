"""Config service: seeding, DB overlay, structural secret exclusion, degradation."""

import json
import re

import pytest

from app.config.config_service import ConfigConflict, ConfigService
from app.config.runtime_model import RuntimeConfig
from tests.conftest import make_settings

SECRET_FIELD_RE = re.compile(r"password|token|secret", re.IGNORECASE)


class FakeConfigRepo:
    def __init__(self):
        self.row: dict | None = None
        self.fail_load = False

    async def seed_if_absent(self, data: dict) -> None:
        if self.row is None:
            self.row = {"data": json.dumps(data), "version": 1,
                        "updated_at": None, "updated_by": "seed"}

    async def load(self):
        if self.fail_load:
            raise ConnectionError("db down")
        return self.row

    async def save(self, data: dict, expected_version: int, updated_by: str):
        if self.row is None or self.row["version"] != expected_version:
            return None
        self.row = {"data": json.dumps(data), "version": expected_version + 1,
                    "updated_at": None, "updated_by": updated_by}
        return self.row["version"]


def service() -> tuple[ConfigService, FakeConfigRepo]:
    repo = FakeConfigRepo()
    return ConfigService(repo, make_settings()), repo


def test_runtime_config_has_no_secret_fields():
    """THE two-tier boundary: secrets must be structurally absent from the DB model."""
    leaked = [name for name in RuntimeConfig.model_fields if SECRET_FIELD_RE.search(name)]
    assert leaked == []


def test_from_settings_maps_every_alert_anti_spam_field():
    """Regression: alert_resolve_grace_cycles was defined on Settings but missing
    from RuntimeConfig/from_settings — silent AttributeError deep in the alert
    state machine at runtime, caught only because a test happened to touch it."""
    settings = make_settings(
        alert_batch_window_seconds=45, alert_repeat_interval_minutes=99,
        alert_resolve_grace_cycles=3, alert_send_resolved=False,
    )
    runtime = RuntimeConfig.from_settings(settings)
    assert runtime.alert_batch_window_seconds == 45
    assert runtime.alert_repeat_interval_minutes == 99
    assert runtime.alert_resolve_grace_cycles == 3
    assert runtime.alert_send_resolved is False


async def test_seed_and_reload_uses_db():
    svc, repo = service()
    await svc.seed_if_absent()
    cfg = await svc.reload()
    assert cfg.source == "db"
    assert cfg.version == 1
    assert cfg.poll_interval_seconds == 30  # seeded from env defaults


async def test_no_row_falls_back_to_env_defaults():
    svc, _ = service()
    cfg = await svc.reload()
    assert cfg.source == "env-fallback"
    assert cfg.version == 0


async def test_db_overlay_wins_over_env():
    svc, _ = service()
    await svc.seed_if_absent()
    await svc.reload()
    await svc.save({"poll_interval_seconds": 45}, updated_by="admin", expected_version=1)
    cfg = await svc.reload()
    assert cfg.poll_interval_seconds == 45
    assert cfg.version == 2


async def test_save_drops_secret_and_unknown_keys():
    svc, repo = service()
    await svc.seed_if_absent()
    await svc.reload()
    await svc.save(
        {"poll_interval_seconds": 45, "telegram_bot_token": "LEAKED", "bogus_key": 1},
        updated_by="admin", expected_version=1,
    )
    stored = repo.row["data"]
    assert "LEAKED" not in stored
    assert "telegram_bot_token" not in stored
    assert "bogus_key" not in stored


async def test_partial_save_preserves_unrelated_fields():
    """Merge-patch contract: a partial save must not reset other fields to defaults."""
    svc, repo = service()
    await svc.seed_if_absent()
    await svc.reload()
    await svc.save({"include_patterns": ["etc.*"]}, updated_by="admin", expected_version=1)
    await svc.save({"poll_interval_seconds": 45}, updated_by="admin", expected_version=2)
    cfg = await svc.reload()
    assert cfg.poll_interval_seconds == 45
    assert cfg.include_patterns == ["etc.*"]  # NOT reset to ["*"]


async def test_reload_merges_env_defaults_for_missing_keys():
    """Keys absent from the stored doc (e.g. fields added later) fall back to ENV
    values, not pydantic class defaults."""
    repo = FakeConfigRepo()
    svc = ConfigService(repo, make_settings(queue_include_patterns="etc.*,billing.*"))
    repo.row = {"data": json.dumps({"poll_interval_seconds": 45}), "version": 1,
                "updated_at": None, "updated_by": "seed"}
    cfg = await svc.reload()
    assert cfg.poll_interval_seconds == 45  # from DB
    assert cfg.include_patterns == ["etc.*", "billing.*"]  # from env, not ["*"]


async def test_version_conflict_raises():
    svc, _ = service()
    await svc.seed_if_absent()
    await svc.reload()
    with pytest.raises(ConfigConflict):
        await svc.save({"poll_interval_seconds": 45}, updated_by="admin", expected_version=99)


async def test_corrupt_row_falls_back_to_env_defaults():
    svc, repo = service()
    await svc.seed_if_absent()
    repo.row["data"] = "{not valid json"
    cfg = await svc.reload()
    assert cfg.source == "env-fallback"
    assert cfg.poll_interval_seconds == 30


async def test_invalid_values_fall_back_to_env_defaults():
    svc, repo = service()
    await svc.seed_if_absent()
    repo.row["data"] = json.dumps({"poll_interval_seconds": 1})  # below floor
    cfg = await svc.reload()
    assert cfg.source == "env-fallback"


async def test_db_unreachable_keeps_last_cached():
    svc, repo = service()
    await svc.seed_if_absent()
    good = await svc.reload()
    repo.fail_load = True
    cfg = await svc.reload()
    assert cfg is good  # unchanged snapshot, no crash


async def test_save_rejects_invalid_overlay():
    svc, _ = service()
    await svc.seed_if_absent()
    await svc.reload()
    with pytest.raises(ValueError):
        await svc.save({"include_patterns": []}, updated_by="admin", expected_version=1)

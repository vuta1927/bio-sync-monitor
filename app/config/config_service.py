"""Runtime config service: env defaults ⊕ DB overlay (DB wins), degrade-not-crash."""

import json
import logging

from pydantic import ValidationError

from app.config.runtime_model import EffectiveConfig, RuntimeConfig
from app.config.settings import Settings
from app.db.repositories.config_repo import ConfigRepo

logger = logging.getLogger("app.config.service")


class ConfigConflict(Exception):
    """Optimistic-concurrency conflict: someone saved a newer config version."""


class ConfigService:
    def __init__(self, repo: ConfigRepo, settings: Settings):
        self._repo = repo
        self._settings = settings
        self._env_default = RuntimeConfig.from_settings(settings)
        self._cached = EffectiveConfig(self._env_default, version=0, source="env-fallback")

    def get(self) -> EffectiveConfig:
        return self._cached

    async def seed_if_absent(self) -> None:
        await self._repo.seed_if_absent(self._env_default.model_dump())

    async def reload(self) -> EffectiveConfig:
        """Load DB overlay. Corrupt data ⇒ env defaults; DB unreachable ⇒ keep last cached.
        A monitor on stale/default config beats one that crash-loops on its own config."""
        try:
            row = await self._repo.load()
        except Exception as exc:
            logger.warning("config reload failed (DB unreachable?), keeping cached v%s: %s",
                           self._cached.version, exc)
            return self._cached
        if row is None:
            self._cached = EffectiveConfig(self._env_default, version=0, source="env-fallback")
            return self._cached
        try:
            data = row["data"]
            stored = json.loads(data) if isinstance(data, str) else data
            # contract: env defaults ⊕ DB overlay — keys missing from the stored doc
            # (e.g. fields added after the row was written) fall back to ENV values,
            # not to pydantic class defaults
            merged = {**self._env_default.model_dump(), **stored}
            runtime = RuntimeConfig.model_validate(merged)
            self._cached = EffectiveConfig(runtime, version=row["version"], source="db")
        except (ValidationError, ValueError, TypeError) as exc:
            logger.error("app_config row invalid, running on env defaults: %s", exc)
            self._cached = EffectiveConfig(self._env_default, version=row["version"],
                                           source="env-fallback")
        return self._cached

    async def save(self, overlay: dict, updated_by: str, expected_version: int) -> EffectiveConfig:
        """Merge-patch semantics: overlay keys are applied on top of the CURRENT effective
        config, so a partial save never silently resets unrelated fields to defaults.
        Unknown/secret keys in overlay are dropped by the model.
        Raises ConfigConflict when expected_version is stale."""
        merged = {**self._cached.runtime.model_dump(), **overlay}
        runtime = RuntimeConfig.model_validate(merged)
        new_version = await self._repo.save(runtime.model_dump(), expected_version, updated_by)
        if new_version is None:
            raise ConfigConflict(
                f"config was modified by someone else (expected v{expected_version})"
            )
        changed = _diff_keys(self._cached.runtime, runtime)
        logger.info("config saved v%s by %s, changed keys: %s", new_version, updated_by,
                    changed or "none")
        self._cached = EffectiveConfig(runtime, version=new_version, source="db")
        return self._cached


def _diff_keys(old: RuntimeConfig, new: RuntimeConfig) -> list[str]:
    old_dump, new_dump = old.model_dump(), new.model_dump()
    return [key for key in new_dump if old_dump.get(key) != new_dump[key]]

"""app_config single-row repository (optimistic versioning)."""

import json

import asyncpg


class ConfigRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def seed_if_absent(self, data: dict) -> None:
        await self._pool.execute(
            "INSERT INTO app_config (id, data, updated_by) VALUES (1, $1::jsonb, 'seed') "
            "ON CONFLICT (id) DO NOTHING",
            json.dumps(data),
        )

    async def load(self) -> asyncpg.Record | None:
        return await self._pool.fetchrow(
            "SELECT data, version, updated_at, updated_by FROM app_config WHERE id = 1"
        )

    async def save(self, data: dict, expected_version: int, updated_by: str) -> int | None:
        """Returns the new version, or None when expected_version was stale."""
        row = await self._pool.fetchrow(
            "UPDATE app_config SET data = $1::jsonb, version = version + 1, "
            "updated_at = now(), updated_by = $2 "
            "WHERE id = 1 AND version = $3 RETURNING version",
            json.dumps(data),
            updated_by,
            expected_version,
        )
        return row["version"] if row else None

"""queue_rule_overrides repository (consumed by rules in phase 03, edited in phase 05)."""

import json

import asyncpg


class OverrideRepo:
    def __init__(self, pool: asyncpg.Pool):
        self._pool = pool

    async def list_all(self) -> list[dict]:
        rows = await self._pool.fetch(
            "SELECT id, vhost, queue_pattern, rule, alerts_enabled, params, note, "
            "updated_at, updated_by FROM queue_rule_overrides ORDER BY id"
        )
        out = []
        for row in rows:
            item = dict(row)
            params = item.get("params")
            # asyncpg returns jsonb as str by default — consumers get a decoded dict
            item["params"] = json.loads(params) if isinstance(params, str) else (params or {})
            out.append(item)
        return out

    async def upsert(
        self,
        *,
        override_id: int | None,
        vhost: str | None,
        queue_pattern: str,
        rule: str | None,
        alerts_enabled: bool,
        params: dict,
        note: str | None,
        updated_by: str,
    ) -> int:
        if override_id is None:
            row = await self._pool.fetchrow(
                "INSERT INTO queue_rule_overrides "
                "(vhost, queue_pattern, rule, alerts_enabled, params, note, updated_by) "
                "VALUES ($1, $2, $3, $4, $5::jsonb, $6, $7) RETURNING id",
                vhost, queue_pattern, rule, alerts_enabled, json.dumps(params), note, updated_by,
            )
            return row["id"]
        await self._pool.execute(
            "UPDATE queue_rule_overrides SET vhost=$2, queue_pattern=$3, rule=$4, "
            "alerts_enabled=$5, params=$6::jsonb, note=$7, updated_by=$8, updated_at=now() "
            "WHERE id=$1",
            override_id, vhost, queue_pattern, rule, alerts_enabled,
            json.dumps(params), note, updated_by,
        )
        return override_id

    async def delete(self, override_id: int) -> bool:
        result = await self._pool.execute(
            "DELETE FROM queue_rule_overrides WHERE id = $1", override_id
        )
        return result.endswith("1")

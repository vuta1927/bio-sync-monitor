"""Daily retention cleanup for snapshots and stale queue_state rows."""

import asyncio
import logging
from contextlib import suppress

from app.config.settings import Settings
from app.db.repositories.queue_state_repo import QueueStateRepo
from app.db.repositories.snapshot_repo import SnapshotRepo

logger = logging.getLogger("app.retention")

DAY_SECONDS = 24 * 3600


class RetentionService:
    def __init__(self, snapshot_repo: SnapshotRepo, state_repo: QueueStateRepo, settings: Settings):
        self._snapshot_repo = snapshot_repo
        self._state_repo = state_repo
        self._settings = settings
        self._stop = asyncio.Event()

    def stop(self) -> None:
        self._stop.set()

    async def run_forever(self) -> None:
        while not self._stop.is_set():
            try:
                await self.cleanup_once()
            except Exception:
                logger.exception("retention cleanup failed; retrying next day")
            with suppress(TimeoutError):
                await asyncio.wait_for(self._stop.wait(), timeout=DAY_SECONDS)

    async def cleanup_once(self) -> None:
        days = self._settings.snapshot_retention_days
        snapshots = await self._snapshot_repo.delete_older_than(days)
        stale_state = await self._state_repo.delete_absent_since(days)
        logger.info("retention: deleted %s snapshots (>%sd) and %s stale queue_state rows",
                    snapshots, days, stale_state)

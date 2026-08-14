"""Poll loop: fetch → filter → persist, one EffectiveConfig snapshot per cycle.

Single-flight via awaited sequential loop + asyncio.Lock (manual trigger in phase 5);
cross-instance exclusivity via Postgres advisory lock.
"""

import asyncio
import logging
import time
from contextlib import suppress
from dataclasses import dataclass, field
from datetime import UTC, datetime

import asyncpg

from app.config.config_service import ConfigService
from app.config.runtime_model import EffectiveConfig
from app.db.repositories.poll_run_repo import PollRunRepo
from app.db.repositories.queue_state_repo import PrevState, QueueStateRepo, StateKey
from app.db.repositories.snapshot_repo import SnapshotRepo
from app.rabbitmq import queue_filter, queue_sample
from app.rabbitmq.mgmt_client import RabbitMgmtClient
from app.rabbitmq.queue_sample import QueueSample

logger = logging.getLogger("app.poller")

ADVISORY_LOCK_ID = 0x42494F51  # "BIOQ" — fixed app-wide polling lock key


@dataclass(frozen=True)
class PollResult:
    """The seam consumed by the rule engine (phase 03)."""

    ok: bool
    ts: datetime
    cfg: EffectiveConfig
    samples: list[QueueSample] = field(default_factory=list)
    previous: dict[StateKey, PrevState] = field(default_factory=dict)
    excluded_count: int = 0
    error: str | None = None
    duration_ms: int = 0
    consecutive_failures: int = 0


class PollService:
    def __init__(
        self,
        pool: asyncpg.Pool,
        client: RabbitMgmtClient,
        config_service: ConfigService,
        snapshot_repo: SnapshotRepo,
        state_repo: QueueStateRepo,
        poll_run_repo: PollRunRepo,
    ):
        self._pool = pool
        self._client = client
        self._config_service = config_service
        self._snapshot_repo = snapshot_repo
        self._state_repo = state_repo
        self._poll_run_repo = poll_run_repo
        self._stop = asyncio.Event()
        self._single_flight = asyncio.Lock()
        self.last_result: PollResult | None = None
        self.consecutive_failures = 0

    def stop(self) -> None:
        self._stop.set()

    async def _sleep(self, seconds: float) -> None:
        # stop-aware sleep so shutdown is immediate
        with suppress(TimeoutError):
            await asyncio.wait_for(self._stop.wait(), timeout=seconds)

    async def run_forever(self) -> None:
        conn = await self._pool.acquire()
        try:
            while not self._stop.is_set():
                if await conn.fetchval("SELECT pg_try_advisory_lock($1)", ADVISORY_LOCK_ID):
                    break
                logger.warning("another instance owns polling; retrying in 30s")
                await self._sleep(30)
            while not self._stop.is_set():
                cfg = await self._config_service.reload()
                try:
                    await self.poll_once(cfg)
                except Exception:
                    logger.exception("poll cycle crashed unexpectedly")
                await self._sleep(cfg.poll_interval_seconds)
        finally:
            with suppress(Exception):
                await asyncio.shield(
                    conn.fetchval("SELECT pg_advisory_unlock($1)", ADVISORY_LOCK_ID)
                )
            await self._pool.release(conn)

    async def poll_once(self, cfg: EffectiveConfig) -> PollResult:
        async with self._single_flight:
            ts = datetime.now(UTC)
            start = time.monotonic()
            try:
                result = await self._fetch_and_persist(cfg, ts, start)
            except Exception as exc:
                duration_ms = int((time.monotonic() - start) * 1000)
                self.consecutive_failures += 1
                error = f"{exc.__class__.__name__}: {exc}"[:500]
                logger.warning("poll failed (%s consecutive): %s",
                               self.consecutive_failures, error)
                with suppress(Exception):  # DB may be the thing that is down
                    await self._poll_run_repo.insert(ts, False, duration_ms, 0, error)
                result = PollResult(ok=False, ts=ts, cfg=cfg, error=error,
                                    duration_ms=duration_ms,
                                    consecutive_failures=self.consecutive_failures)
            self.last_result = result
            return result

    async def _fetch_and_persist(
        self, cfg: EffectiveConfig, ts: datetime, start: float
    ) -> PollResult:
        vhosts: list[str | None] = list(cfg.vhosts) or [None]  # None ⇒ all vhosts in one call
        raw: list[dict] = []
        for vhost in vhosts:
            raw.extend(await self._client.list_queues(vhost))
        filtered = queue_filter.select([queue_sample.from_api(item) for item in raw], cfg.runtime)
        previous = await self._state_repo.load_all()
        await self._snapshot_repo.insert_batch(ts, filtered.selected)
        await self._state_repo.upsert_batch(ts, filtered.selected)
        duration_ms = int((time.monotonic() - start) * 1000)
        await self._poll_run_repo.insert(ts, True, duration_ms, len(filtered.selected), None)
        self.consecutive_failures = 0
        if duration_ms > cfg.poll_interval_seconds * 1000:
            logger.warning("poll took %sms > interval %ss", duration_ms, cfg.poll_interval_seconds)
        logger.debug("poll ok: %s queues (%s excluded) in %sms",
                     len(filtered.selected), filtered.excluded_count, duration_ms)
        return PollResult(ok=True, ts=ts, cfg=cfg, samples=filtered.selected,
                          previous=previous, excluded_count=filtered.excluded_count,
                          duration_ms=duration_ms, consecutive_failures=0)

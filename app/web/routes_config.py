"""Config screen API: read/write runtime config, override CRUD, preview,
test-connection, test-message.

Write endpoints are the only mutation surface in the product — all behind
router-level auth, all logging `actor`.
"""

import logging
import time

from fastapi import APIRouter, Depends, HTTPException, Request
from pydantic import ValidationError

from app.alerts.test_sender import TestSendCooldown
from app.config.config_service import ConfigConflict
from app.rabbitmq import queue_filter
from app.rabbitmq.mgmt_client import MgmtApiError
from app.rabbitmq.queue_sample import QueueSample
from app.web.auth import require_auth
from app.web.config_schemas import (
    ConfigResponse,
    ConfigUpdateRequest,
    OverrideRequest,
    PreviewMatchesRequest,
    TestMessageRequest,
    build_secrets_status,
)

logger = logging.getLogger("app.web.config")

router = APIRouter(prefix="/api/config", dependencies=[Depends(require_auth)])

TEST_CONNECTION_COOLDOWN_S = 10


@router.get("")
async def get_config(request: Request) -> ConfigResponse:
    state = request.app.state
    row = await state.config_repo.load()
    cfg = state.config_service.get()
    return ConfigResponse(
        data=cfg.runtime, version=cfg.version,
        updated_by=row["updated_by"] if row else "seed",
        updated_at=row["updated_at"] if row else None,
        secrets_status=build_secrets_status(state.settings),
    )


@router.put("")
async def put_config(
    request: Request, body: ConfigUpdateRequest, actor: str = Depends(require_auth)
) -> ConfigResponse:
    state = request.app.state
    try:
        cfg = await state.config_service.save(
            body.data, updated_by=actor, expected_version=body.version
        )
    except ConfigConflict as exc:
        raise HTTPException(status_code=409, detail=str(exc)) from None
    except ValidationError as exc:
        errors = [
            {"field": ".".join(str(part) for part in err["loc"]), "message": err["msg"]}
            for err in exc.errors(include_url=False, include_input=False)
        ]
        raise HTTPException(status_code=422, detail=errors) from None
    row = await state.config_repo.load()
    return ConfigResponse(
        data=cfg.runtime, version=cfg.version, updated_by=actor,
        updated_at=row["updated_at"] if row else None,
        secrets_status=build_secrets_status(state.settings),
    )


@router.post("/preview-matches")
async def preview_matches(request: Request, body: PreviewMatchesRequest) -> dict:
    """Runs the SAME queue_filter.select() the poller uses, against the last
    known queue list (queue_state) — no RabbitMQ round-trip, and the preview
    can only reflect vhosts already seen by a prior poll cycle."""
    state = request.app.state
    current = state.config_service.get().runtime
    try:
        preview_cfg = current.model_copy(update={
            "vhosts": body.vhosts, "auto_discover": body.auto_discover,
            "include_patterns": body.include_patterns or ["*"],
            "exclude_patterns": body.exclude_patterns,
            "dlq_patterns": body.dlq_patterns,
        })
    except Exception as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from None

    rows = await state.queue_state_repo.list_current()
    if body.vhosts:
        rows = [r for r in rows if r.vhost in body.vhosts]
    samples = [
        QueueSample(vhost=r.vhost, name=r.queue, messages=0, messages_ready=0,
                   messages_unacked=0, consumers=0, publish_rate=0.0, deliver_rate=0.0,
                   ack_rate=0.0, publish_total=None)
        for r in rows
    ]
    result = queue_filter.select(samples, preview_cfg)
    dlq_count = sum(1 for s in result.selected if s.is_dlq)
    return {
        "matched": len(result.selected), "normal": len(result.selected) - dlq_count,
        "dlq": dlq_count, "excluded": result.excluded_count,
        "sample": [s.name for s in result.selected[:50]],
    }


@router.post("/test-connection")
async def test_connection(request: Request, actor: str = Depends(require_auth)) -> dict:
    # scoped to app.state (not a module-level global) — matches every other
    # piece of runtime state in this service and keeps test apps isolated
    state = request.app.state
    now = time.monotonic()
    last = getattr(state, "last_test_connection_at", None)
    if last is not None and (now - last) < TEST_CONNECTION_COOLDOWN_S:
        raise HTTPException(status_code=429, detail="test connection is cooling down")
    state.last_test_connection_at = now
    logger.info("test-connection triggered by %s", actor)

    client = state.mgmt_client
    start = time.monotonic()
    try:
        overview = await client.overview()
    except MgmtApiError as exc:
        return {
            "ok": False, "error": str(exc),
            "latency_ms": int((time.monotonic() - start) * 1000),
        }
    return {
        "ok": True, "latency_ms": int((time.monotonic() - start) * 1000),
        "rabbitmq_version": overview.get("rabbitmq_version"),
        "cluster_name": overview.get("cluster_name"),
    }


@router.post("/test-message")
async def test_message(
    request: Request, body: TestMessageRequest, actor: str = Depends(require_auth)
) -> dict:
    state = request.app.state
    channel = state.channels.get(body.channel)
    if channel is None:
        raise HTTPException(status_code=404, detail=f"unknown channel: {body.channel}")
    rate_limiter = state.rate_limiters.get(body.channel)
    try:
        result = await state.test_sender.send_test(
            body.channel, channel, body.target_override, rate_limiter, actor
        )
    except TestSendCooldown as exc:
        raise HTTPException(status_code=429, detail=str(exc)) from None
    return {"ok": result.ok, "latency_ms": result.latency_ms, "error": result.error}


@router.get("/overrides")
async def list_overrides(request: Request) -> dict:
    rows = await request.app.state.override_repo.list_all()
    return {"overrides": rows}


@router.post("/overrides")
async def create_override(
    request: Request, body: OverrideRequest, actor: str = Depends(require_auth)
) -> dict:
    _validate_override(body)
    override_id = await request.app.state.override_repo.upsert(
        override_id=None, vhost=body.vhost, queue_pattern=body.queue_pattern,
        rule=body.rule, alerts_enabled=body.alerts_enabled, params=body.params,
        note=body.note, updated_by=actor,
    )
    return {"id": override_id}


@router.put("/overrides/{override_id}")
async def update_override(
    request: Request, override_id: int, body: OverrideRequest, actor: str = Depends(require_auth)
) -> dict:
    _validate_override(body)
    await request.app.state.override_repo.upsert(
        override_id=override_id, vhost=body.vhost, queue_pattern=body.queue_pattern,
        rule=body.rule, alerts_enabled=body.alerts_enabled, params=body.params,
        note=body.note, updated_by=actor,
    )
    return {"id": override_id}


@router.delete("/overrides/{override_id}")
async def delete_override(
    request: Request, override_id: int, actor: str = Depends(require_auth)
) -> dict:
    deleted = await request.app.state.override_repo.delete(override_id)
    if not deleted:
        raise HTTPException(status_code=404, detail="override not found")
    logger.info("override %s deleted by %s", override_id, actor)
    return {"deleted": True}


_KNOWN_RULES = {"no_consumer_backlog", "high_backlog", "dlq_growth", "monitor_scrape_failed"}
_ALLOWED_PARAM_KEYS = {"for_minutes", "min_ready", "threshold", "min_delta"}


def _validate_override(body: OverrideRequest) -> None:
    if not body.queue_pattern.strip():
        raise HTTPException(status_code=422, detail="queue_pattern must not be empty")
    if body.rule is not None and body.rule not in _KNOWN_RULES:
        raise HTTPException(status_code=422, detail=f"unknown rule: {body.rule}")
    unknown_keys = set(body.params) - _ALLOWED_PARAM_KEYS
    if unknown_keys:
        raise HTTPException(status_code=422, detail=f"unknown param keys: {sorted(unknown_keys)}")

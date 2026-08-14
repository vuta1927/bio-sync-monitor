"""JSON API endpoints backing the dashboard pages (also usable for integrations).

Every list endpoint clamps limit/days server-side — a client asking for
limit=99999 gets 500, not a full-table dump.
"""

import logging

from fastapi import APIRouter, Depends, HTTPException, Query, Request

from app.db.repositories.alert_repo import AlertRepo
from app.db.repositories.dlq_event_repo import DlqEventRepo
from app.db.repositories.notification_repo import NotificationRepo
from app.db.repositories.queue_state_repo import CurrentQueueRow, QueueStateRepo
from app.db.repositories.report_repo import ReportRepo
from app.web.auth import require_auth

logger = logging.getLogger("app.web.api")

router = APIRouter(prefix="/api", dependencies=[Depends(require_auth)])


def _clamp(value: int, lo: int, hi: int) -> int:
    return max(lo, min(hi, value))


def _queue_json(row: CurrentQueueRow) -> dict:
    return {
        "vhost": row.vhost, "queue": row.queue, "last_ts": row.last_ts,
        "messages": row.messages, "messages_ready": row.messages_ready,
        "messages_unacked": row.messages_unacked, "consumers": row.consumers,
        "publish_rate": row.publish_rate, "deliver_rate": row.deliver_rate,
        "ack_rate": row.ack_rate, "is_dlq": row.is_dlq,
        "no_consumer_backlog": (
            not row.is_dlq and row.consumers == 0 and row.messages_ready > 0
        ),
    }


@router.get("/queues")
async def api_queues(request: Request) -> dict:
    repo: QueueStateRepo = request.app.state.queue_state_repo
    rows = await repo.list_current()
    return {"queues": [_queue_json(r) for r in rows]}


@router.get("/dlq-events")
async def api_dlq_events(
    request: Request,
    queue: str | None = None,
    days: int = Query(14),
    limit: int = Query(100),
    offset: int = Query(0, ge=0),
) -> dict:
    repo: DlqEventRepo = request.app.state.dlq_event_repo
    days, limit = _clamp(days, 1, 90), _clamp(limit, 1, 500)
    events = await repo.list_filtered(queue=queue, days=days, limit=limit, offset=offset)
    total = await repo.count_filtered(queue=queue, days=days)
    daily = await repo.daily_counts(days=days)
    return {
        "events": [dict(row) for row in events],
        "total": total,
        "daily_counts": [dict(row) for row in daily],
    }


@router.get("/alerts")
async def api_alerts(
    request: Request,
    state: str | None = None,
    rule: str | None = None,
    limit: int = Query(100),
    offset: int = Query(0, ge=0),
) -> dict:
    repo: AlertRepo = request.app.state.alert_repo
    limit = _clamp(limit, 1, 500)
    rows = await repo.list_filtered(state=state, rule=rule, limit=limit, offset=offset)
    total = await repo.count_filtered(state=state, rule=rule)
    return {"alerts": [_alert_json(r) for r in rows], "total": total}


def _alert_json(row) -> dict:
    duration_s = None
    if row.started_at:
        end = row.resolved_at or row.last_seen
        duration_s = max(0, int((end - row.started_at).total_seconds()))
    return {
        "id": row.id, "dedup_key": row.dedup_key, "rule": row.rule, "vhost": row.vhost,
        "queue": row.queue, "state": row.state, "severity": row.severity,
        "first_seen": row.first_seen, "started_at": row.started_at, "last_seen": row.last_seen,
        "resolved_at": row.resolved_at, "last_notified_at": row.last_notified_at,
        "notify_count": row.notify_count, "event_total": row.event_total,
        "annotations": row.annotations, "duration_s": duration_s,
    }


@router.get("/notifications")
async def api_notifications(request: Request, limit: int = Query(100)) -> dict:
    repo: NotificationRepo = request.app.state.notification_repo
    limit = _clamp(limit, 1, 500)
    rows = await repo.list_recent(limit=limit)
    return {"notifications": [dict(row) for row in rows]}


@router.get("/reports/daily")
async def api_reports_daily(request: Request, days: int = Query(30)) -> dict:
    repo: ReportRepo = request.app.state.report_repo
    tz = request.app.state.settings.display_timezone
    days = _clamp(days, 1, 90)
    rows = await repo.daily_summary(days, tz)
    return {"days": [dict(row) for row in rows]}


@router.get("/reports/weekly")
async def api_reports_weekly(request: Request, weeks: int = Query(12)) -> dict:
    repo: ReportRepo = request.app.state.report_repo
    tz = request.app.state.settings.display_timezone
    weeks = _clamp(weeks, 1, 52)
    rows = await repo.weekly_summary(weeks, tz)
    return {"weeks": [dict(row) for row in rows]}


@router.get("/reports/top-queues")
async def api_reports_top_queues(request: Request, days: int = Query(30)) -> dict:
    repo: ReportRepo = request.app.state.report_repo
    days = _clamp(days, 1, 90)
    rows = await repo.top_queues(days)
    return {"queues": [dict(row) for row in rows]}


@router.get("/reports/firing-minutes")
async def api_reports_firing_minutes(request: Request, days: int = Query(30)) -> dict:
    repo: ReportRepo = request.app.state.report_repo
    days = _clamp(days, 1, 90)
    rows = await repo.alert_firing_minutes(days)
    return {"rules": [dict(row) for row in rows]}


@router.post("/poll-now")
async def api_poll_now(request: Request, actor: str = Depends(require_auth)) -> dict:
    logger.info("manual poll triggered by %s", actor)
    result = await request.app.state.poll_service.trigger_manual()
    if result is None:
        raise HTTPException(status_code=409, detail="a poll is already in flight")
    return {"ok": result.ok, "queue_count": len(result.samples), "error": result.error}

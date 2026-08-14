"""Server-rendered pages. First load renders with real data (no blank-then-fetch
flash); JS refreshes table bodies afterward."""

from pathlib import Path
from zoneinfo import ZoneInfo

from fastapi import APIRouter, Depends, Request
from fastapi.responses import HTMLResponse
from fastapi.templating import Jinja2Templates

from app.web.auth import require_auth
from app.web.config_schemas import build_secrets_status

router = APIRouter(dependencies=[Depends(require_auth)])
templates = Jinja2Templates(directory=Path(__file__).parent / "templates")


def _fmt_dt(value, tz: str = "Asia/Ho_Chi_Minh") -> str:
    if value is None:
        return "—"
    return value.astimezone(ZoneInfo(tz)).strftime("%Y-%m-%d %H:%M:%S")


templates.env.filters["fmt_dt"] = _fmt_dt


def _nav_ctx(request: Request, active: str) -> dict:
    state = request.app.state
    poll_service = state.poll_service
    last = poll_service.last_result if poll_service else None
    return {
        "request": request, "active": active,
        "mgmt_url": state.settings.rabbitmq_mgmt_url,
        "last_poll_at": last.ts if last else None,
        "last_poll_ok": last.ok if last else None,
        "poll_interval_seconds": state.config_service.get().runtime.poll_interval_seconds,
        "tz": state.settings.display_timezone,
    }


@router.get("/", response_class=HTMLResponse)
async def page_overview(request: Request):
    state = request.app.state
    queues = await state.queue_state_repo.list_current()
    active_alerts = await state.alert_repo.count_filtered(state="firing", rule=None)
    pending_alerts = await state.alert_repo.count_filtered(state="pending", rule=None)
    dlq_today = await state.dlq_event_repo.count_filtered(queue=None, days=1)
    stuck = [q for q in queues if not q.is_dlq and q.consumers == 0 and q.messages_ready > 0]
    ctx = _nav_ctx(request, "overview") | {
        "queues": queues, "queue_count": len(queues),
        "active_alerts": active_alerts, "pending_alerts": pending_alerts,
        "dlq_today": dlq_today, "stuck_queues": stuck,
    }
    return templates.TemplateResponse(request, "overview.html", ctx)


@router.get("/queues", response_class=HTMLResponse)
async def page_queues(request: Request):
    state = request.app.state
    queues = await state.queue_state_repo.list_current()
    ctx = _nav_ctx(request, "queues") | {"queues": queues}
    return templates.TemplateResponse(request, "queues.html", ctx)


@router.get("/dlq", response_class=HTMLResponse)
async def page_dlq(request: Request):
    state = request.app.state
    events = await state.dlq_event_repo.list_filtered(queue=None, days=14, limit=100, offset=0)
    daily = await state.dlq_event_repo.daily_counts(days=14)
    ctx = _nav_ctx(request, "dlq") | {"events": events, "daily_counts": daily}
    return templates.TemplateResponse(request, "dlq.html", ctx)


@router.get("/alerts", response_class=HTMLResponse)
async def page_alerts(request: Request):
    state = request.app.state
    alerts = await state.alert_repo.list_filtered(state=None, rule=None, limit=100, offset=0)
    notifications = await state.notification_repo.list_recent(limit=50)
    ctx = _nav_ctx(request, "alerts") | {"alerts": alerts, "notifications": notifications}
    return templates.TemplateResponse(request, "alerts.html", ctx)


@router.get("/reports", response_class=HTMLResponse)
async def page_reports(request: Request):
    state = request.app.state
    tz = state.settings.display_timezone
    daily = await state.report_repo.daily_summary(30, tz)
    weekly = await state.report_repo.weekly_summary(12, tz)
    top_queues = await state.report_repo.top_queues(30)
    firing_minutes = await state.report_repo.alert_firing_minutes(30)
    ctx = _nav_ctx(request, "reports") | {
        "daily": daily, "weekly": weekly,
        "top_queues": top_queues, "firing_minutes": firing_minutes,
    }
    return templates.TemplateResponse(request, "reports.html", ctx)


@router.get("/config", response_class=HTMLResponse)
async def page_config(request: Request):
    state = request.app.state
    cfg = state.config_service.get()
    row = await state.config_repo.load()
    overrides = await state.override_repo.list_all()
    ctx = _nav_ctx(request, "config") | {
        "cfg": cfg.runtime, "version": cfg.version,
        "updated_by": row["updated_by"] if row else "seed",
        "updated_at": row["updated_at"] if row else None,
        "secrets_status": build_secrets_status(state.settings),
        "overrides": overrides,
    }
    return templates.TemplateResponse(request, "config.html", ctx)

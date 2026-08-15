"""FastAPI app factory: lifespan wires DB pool, migrations, config service, poller."""

import asyncio
import logging
import time
from contextlib import asynccontextmanager, suppress
from pathlib import Path

from fastapi import FastAPI
from fastapi.staticfiles import StaticFiles

from app import __version__
from app.alerts.channels.smtp_channel import SmtpChannel
from app.alerts.channels.telegram_channel import TelegramChannel
from app.alerts.dispatcher import NotificationDispatcher
from app.alerts.notification import Notification
from app.alerts.rate_limiter import RateLimiter
from app.alerts.test_sender import TestSender
from app.config import get_settings
from app.config.config_service import ConfigService
from app.db.migrate import run_migrations
from app.db.pool import create_pool
from app.db.repositories.alert_repo import AlertRepo
from app.db.repositories.config_repo import ConfigRepo
from app.db.repositories.dlq_event_repo import DlqEventRepo
from app.db.repositories.notification_repo import NotificationRepo
from app.db.repositories.override_repo import OverrideRepo
from app.db.repositories.poll_run_repo import PollRunRepo
from app.db.repositories.queue_state_repo import QueueStateRepo
from app.db.repositories.report_repo import ReportRepo
from app.db.repositories.snapshot_repo import SnapshotRepo
from app.logging_setup import configure_logging, redact
from app.poller.poll_service import PollService
from app.poller.retention_service import RetentionService
from app.rabbitmq.mgmt_client import RabbitMgmtClient
from app.rules.engine import RuleEngine
from app.rules.scrape_failure_tracker import ScrapeFailureTracker
from app.web.routes_api import router as api_router
from app.web.routes_config import router as config_router
from app.web.routes_pages import router as pages_router

logger = logging.getLogger("app.main")


@asynccontextmanager
async def lifespan(app: FastAPI):
    settings = get_settings()  # fail fast: invalid config aborts startup here
    configure_logging(settings.log_level)
    logger.info("starting bio-queue-monitor v%s", __version__)
    logger.info("effective config: %s", redact(settings.model_dump()))
    if not settings.rabbitmq_verify_tls:
        logger.warning("RABBITMQ_VERIFY_TLS=false — TLS verification disabled")
    app.state.started_at = time.monotonic()

    pool = await create_pool(settings.database_url.get_secret_value())
    await run_migrations(pool)

    client = RabbitMgmtClient(
        base_url=settings.rabbitmq_mgmt_url,
        user=settings.rabbitmq_user,
        password=settings.rabbitmq_password.get_secret_value(),
        timeout_seconds=settings.poll_timeout_seconds,
        verify_tls=settings.rabbitmq_verify_tls,
    )
    config_repo = ConfigRepo(pool)
    config_service = ConfigService(config_repo, settings)
    await config_service.seed_if_absent()
    await config_service.reload()

    snapshot_repo, state_repo = SnapshotRepo(pool), QueueStateRepo(pool)
    poll_run_repo = PollRunRepo(pool)
    override_repo = OverrideRepo(pool)
    dlq_event_repo = DlqEventRepo(pool)
    report_repo = ReportRepo(pool)
    scrape_tracker = ScrapeFailureTracker(await poll_run_repo.leading_failure_count())
    rule_engine = RuleEngine(dlq_event_repo, scrape_tracker)

    alert_repo = AlertRepo(pool)
    notification_repo = NotificationRepo(pool)
    telegram_channel = TelegramChannel(
        bot_token=settings.telegram_bot_token.get_secret_value(),
        default_chat_id=settings.telegram_chat_id,  # env fallback only; live chat id comes from cfg
    )
    smtp_channel = SmtpChannel(
        host=settings.smtp_host,
        port=settings.smtp_port,
        username=settings.smtp_user,
        password=settings.smtp_password.get_secret_value(),
        from_addr=settings.smtp_from,
        default_recipients=settings.smtp_recipients,  # env fallback; live recipients come from cfg
        use_starttls=settings.smtp_starttls,
    )
    channels = {"telegram": telegram_channel, "smtp": smtp_channel}
    rate_limiters = {"telegram": RateLimiter(max_per_min=settings.telegram_max_msg_per_min)}
    dispatcher = NotificationDispatcher(
        config_service=config_service, settings=settings, alert_repo=alert_repo,
        notification_repo=notification_repo, channels=channels, rate_limiters=rate_limiters,
    )
    test_sender = TestSender(notification_repo)

    poll_service = PollService(pool, client, config_service, snapshot_repo,
                               state_repo, poll_run_repo,
                               rule_engine=rule_engine, override_repo=override_repo,
                               alert_repo=alert_repo, dispatcher=dispatcher)
    retention_service = RetentionService(snapshot_repo, state_repo, settings)

    # startup reconciliation: firing alerts never notified (e.g. after a crash
    # mid-cycle) get queued once — never duplicated on a clean restart.
    unnotified = await alert_repo.firing_unnotified()
    if unnotified:
        await dispatcher.enqueue([Notification("firing", row) for row in unnotified])
        logger.info("startup reconciliation: queued %s un-notified firing alerts", len(unnotified))

    tasks = [
        asyncio.create_task(poll_service.run_forever(), name="poller"),
        asyncio.create_task(retention_service.run_forever(), name="retention"),
        asyncio.create_task(dispatcher.run_forever(), name="dispatcher"),
    ]
    app.state.pool = pool
    app.state.settings = settings
    app.state.config_service = config_service
    app.state.config_repo = config_repo
    app.state.poll_service = poll_service
    app.state.mgmt_client = client
    app.state.dispatcher = dispatcher
    app.state.test_sender = test_sender
    app.state.alert_repo = alert_repo
    app.state.notification_repo = notification_repo
    app.state.channels = channels
    app.state.rate_limiters = rate_limiters
    app.state.queue_state_repo = state_repo
    app.state.dlq_event_repo = dlq_event_repo
    app.state.override_repo = override_repo
    app.state.report_repo = report_repo

    yield

    poll_service.stop()
    retention_service.stop()
    dispatcher.stop()
    _, pending = await asyncio.wait(tasks, timeout=10)
    for task in pending:  # stop-event should suffice; cancel is the backstop
        task.cancel()
        with suppress(asyncio.CancelledError):
            await task
    await client.aclose()
    await telegram_channel.aclose()
    try:
        # a leaked/unreleased connection would make close() wait forever
        await asyncio.wait_for(pool.close(), timeout=10)
    except Exception:
        logger.warning("pool close timed out; terminating connections")
        pool.terminate()
    logger.info("shutdown complete")


def create_app() -> FastAPI:
    app = FastAPI(title="bio-queue-monitor", version=__version__, lifespan=lifespan)
    # fallback so /healthz never 500s even if lifespan didn't run (lifespan overwrites it)
    app.state.started_at = time.monotonic()

    static_dir = Path(__file__).parent / "web" / "static"
    app.mount("/static", StaticFiles(directory=static_dir), name="static")
    app.include_router(pages_router)
    app.include_router(api_router)
    app.include_router(config_router)

    @app.get("/healthz")
    async def healthz() -> dict:
        body: dict = {
            "status": "ok",
            "version": __version__,
            "uptime_s": round(time.monotonic() - app.state.started_at, 1),
        }
        pool = getattr(app.state, "pool", None)
        if pool is not None:
            try:
                await asyncio.wait_for(pool.fetchval("SELECT 1"), timeout=2)
                body["db_ok"] = True
            except Exception as exc:
                logger.warning("healthz db check failed: %r", exc)
                body["db_ok"] = False
                body["status"] = "degraded"
        config_service = getattr(app.state, "config_service", None)
        if config_service is not None:
            body["config_version"] = config_service.get().version
        poll_service = getattr(app.state, "poll_service", None)
        last = poll_service.last_result if poll_service else None
        if last is not None:
            body["last_poll_at"] = last.ts.isoformat()
            body["last_poll_ok"] = last.ok
            if not last.ok:
                body["status"] = "degraded"
        return body

    return app


app = create_app()

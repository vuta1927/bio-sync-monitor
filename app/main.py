"""FastAPI app factory. Lifespan is the attach point for the DB pool and poller (phase 2+)."""

import logging
import time
from contextlib import asynccontextmanager

from fastapi import FastAPI

from app import __version__
from app.config import get_settings
from app.logging_setup import configure_logging, redact

logger = logging.getLogger("app.main")


@asynccontextmanager
async def lifespan(app: FastAPI):
    settings = get_settings()  # fail fast: invalid config aborts startup here
    configure_logging(settings.log_level)
    logger.info("starting bio-queue-monitor v%s", __version__)
    logger.info("effective config: %s", redact(settings.model_dump()))
    app.state.started_at = time.monotonic()
    yield
    logger.info("shutdown complete")


def create_app() -> FastAPI:
    app = FastAPI(title="bio-queue-monitor", version=__version__, lifespan=lifespan)
    # fallback so /healthz never 500s even if lifespan didn't run (lifespan overwrites it)
    app.state.started_at = time.monotonic()

    @app.get("/healthz")
    async def healthz() -> dict:
        uptime = time.monotonic() - app.state.started_at
        return {"status": "ok", "version": __version__, "uptime_s": round(uptime, 1)}

    return app


app = create_app()

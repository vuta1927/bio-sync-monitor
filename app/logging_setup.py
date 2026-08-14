"""Structured logging with UTC timestamps and secret redaction."""

import logging
import re
import sys
import time
from typing import Any

from pydantic import SecretStr

# any config key matching this is masked before logging
_SECRET_KEY_RE = re.compile(r"password|token|secret", re.IGNORECASE)
# userinfo password inside URLs/DSNs: scheme://user:PASSWORD@host
_URL_USERINFO_RE = re.compile(r"(\w[\w+.-]*://[^/:@\s]+:)[^@\s]+(@)")
_MASK = "***"

_LOG_FORMAT = "%(asctime)s.%(msecs)03dZ %(levelname)s %(name)s %(message)s"
_DATE_FORMAT = "%Y-%m-%dT%H:%M:%S"


def configure_logging(level: str = "INFO") -> None:
    logging.Formatter.converter = time.gmtime  # UTC everywhere
    handler = logging.StreamHandler(sys.stdout)
    handler.setFormatter(logging.Formatter(_LOG_FORMAT, datefmt=_DATE_FORMAT))

    root = logging.getLogger()
    root.handlers.clear()
    root.addHandler(handler)
    root.setLevel(level.upper())

    # align uvicorn loggers with our handler instead of their defaults
    for name in ("uvicorn", "uvicorn.error", "uvicorn.access"):
        logging.getLogger(name).handlers.clear()
        logging.getLogger(name).propagate = True

    # httpx logs full request URLs at INFO — the Telegram bot token lives in the
    # URL path (/bot<token>/sendMessage), so this must stay above INFO regardless
    # of LOG_LEVEL, not just for RabbitMQ Management API calls.
    logging.getLogger("httpx").setLevel(logging.WARNING)


def _mask_value(key: str, value: Any) -> Any:
    if isinstance(value, SecretStr):
        return _MASK if value.get_secret_value() else ""
    if _SECRET_KEY_RE.search(key) and value:
        return _MASK
    if isinstance(value, str):
        # catch passwords embedded in DSNs/URLs regardless of the key name
        return _URL_USERINFO_RE.sub(rf"\1{_MASK}\2", value)
    return value


def redact(mapping: dict[str, Any]) -> dict[str, Any]:
    """Mask secret values (by key name, SecretStr type, or URL userinfo) for safe logging."""
    return {key: _mask_value(key, value) for key, value in mapping.items()}

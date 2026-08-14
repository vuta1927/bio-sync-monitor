"""Structured logging with UTC timestamps and secret redaction."""

import logging
import re
import sys
import time
from typing import Any

# any config key matching this is masked before logging
_SECRET_KEY_RE = re.compile(r"password|token|secret", re.IGNORECASE)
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


def redact(mapping: dict[str, Any]) -> dict[str, Any]:
    """Mask values of secret-like keys so config can be logged safely."""
    return {
        key: _MASK if _SECRET_KEY_RE.search(key) and value else value
        for key, value in mapping.items()
    }

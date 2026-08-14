"""Router-level HTTP Basic auth dependency.

Applied at the router level (not per-route) so no route can be forgotten.
`/healthz` is mounted on a separate router that never includes this
dependency — container healthchecks must stay unauthenticated.
"""

import secrets

from fastapi import Depends, HTTPException
from fastapi.security import HTTPBasic, HTTPBasicCredentials

from app.config.settings import Settings, get_settings

_security = HTTPBasic(auto_error=False)


def require_auth(
    credentials: HTTPBasicCredentials | None = Depends(_security),
    settings: Settings = Depends(get_settings),
) -> str:
    """Returns the authenticated username (used as `actor` for audit fields)."""
    if not settings.dashboard_auth_enabled:
        return "auth-disabled"

    unauthorized = HTTPException(
        status_code=401, detail="Unauthorized",
        headers={"WWW-Authenticate": 'Basic realm="bio-queue-monitor"'},
    )
    if credentials is None:
        raise unauthorized

    user_ok = secrets.compare_digest(credentials.username, settings.dashboard_user)
    pass_ok = secrets.compare_digest(
        credentials.password, settings.dashboard_password.get_secret_value()
    )
    if not (user_ok and pass_ok):
        raise unauthorized  # generic message — no "user not found" leak
    return credentials.username

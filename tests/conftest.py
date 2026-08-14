"""Shared test helpers."""

from app.config.settings import Settings

# Re-export integration fixtures so they're available to all test suites
# (including e2e, a sibling directory) via normal pytest fixture resolution.
# NOT re-exporting pytest_configure: that hook fires for every pytest
# invocation at collection time, before -m marker filtering applies, so it
# broke unit-only runs with no docker services up (see tests/integration/conftest.py).
from tests.integration.conftest import (
    db_pool,
    env_test_settings,
    rabbitmq_client,
    rabbitmq_http_client,
)

__all__ = [
    "make_settings",
    "db_pool",
    "env_test_settings",
    "rabbitmq_client",
    "rabbitmq_http_client",
]


BASE_SETTINGS = {
    "_env_file": None,
    "database_url": "postgresql://u:p@localhost:5432/bioqueue",
    "rabbitmq_mgmt_url": "http://localhost:15672",
    "rabbitmq_password": "s3cret",
    "dashboard_password": "dash-pass",
}


def make_settings(**overrides) -> Settings:
    return Settings(**{**BASE_SETTINGS, **overrides})

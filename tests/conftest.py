"""Shared test helpers."""

from app.config.settings import Settings

BASE_SETTINGS = {
    "_env_file": None,
    "database_url": "postgresql://u:p@localhost:5432/bioqueue",
    "rabbitmq_mgmt_url": "http://localhost:15672",
    "rabbitmq_password": "s3cret",
    "dashboard_password": "dash-pass",
}


def make_settings(**overrides) -> Settings:
    return Settings(**{**BASE_SETTINGS, **overrides})

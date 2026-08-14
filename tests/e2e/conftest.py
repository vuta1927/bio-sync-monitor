"""E2E test fixtures: full app wiring with injectable FakeChannel and FakeClock."""

from collections.abc import AsyncGenerator

import pytest

from app.alerts.dispatcher import NotificationDispatcher
from app.config.config_service import ConfigService
from app.db.repositories.alert_repo import AlertRepo
from app.db.repositories.config_repo import ConfigRepo
from app.db.repositories.notification_repo import NotificationRepo
from app.rabbitmq.mgmt_client import RabbitMgmtClient
from app.rules.engine import RuleEngine
from app.rules.scrape_failure_tracker import ScrapeFailureTracker
from tests.conftest import make_settings
from tests.fakes.fake_channel import FakeChannel
from tests.fakes.fake_clock import FakeClock
from tests.integration.conftest import (
    TEST_RABBITMQ_MGMT_URL,
    TEST_RABBITMQ_PASSWORD,
    TEST_RABBITMQ_USER,
)


class NoSleep:
    """Async sleep mock that returns immediately."""
    async def __call__(self, seconds: float) -> None:
        return None


@pytest.fixture
async def e2e_fake_clock() -> FakeClock:
    """Injectable clock for time-dependent E2E tests."""
    return FakeClock(start_time=0.0)


@pytest.fixture
async def e2e_fake_channel() -> FakeChannel:
    """FakeChannel for capturing dispatched notifications in E2E tests."""
    return FakeChannel(name="fake_channel")


@pytest.fixture
async def e2e_config_service(db_pool) -> AsyncGenerator[ConfigService, None]:
    """ConfigService wired to real Postgres."""
    config_repo = ConfigRepo(db_pool)
    settings = make_settings()
    service = ConfigService(config_repo, settings)
    await service.seed_if_absent()
    await service.reload()
    yield service


@pytest.fixture
async def e2e_dispatcher(
    db_pool,
    e2e_config_service: ConfigService,
    e2e_fake_channel: FakeChannel,
    e2e_fake_clock: FakeClock,
) -> AsyncGenerator[NotificationDispatcher, None]:
    """NotificationDispatcher with FakeChannel and injected clock."""
    alert_repo = AlertRepo(db_pool)
    notification_repo = NotificationRepo(db_pool)
    settings = make_settings()

    dispatcher = NotificationDispatcher(
        config_service=e2e_config_service,
        settings=settings,
        alert_repo=alert_repo,
        notification_repo=notification_repo,
        channels={"fake_channel": e2e_fake_channel},
        rate_limiters={},
        clock=e2e_fake_clock,
        sleep=NoSleep(),
    )
    yield dispatcher


@pytest.fixture
async def e2e_mgmt_client() -> AsyncGenerator[RabbitMgmtClient, None]:
    """RabbitMQ Management API client for E2E tests."""
    client = RabbitMgmtClient(
        base_url=TEST_RABBITMQ_MGMT_URL,
        user=TEST_RABBITMQ_USER,
        password=TEST_RABBITMQ_PASSWORD,
        timeout_seconds=10,
    )
    yield client
    await client.aclose()


@pytest.fixture
async def e2e_rule_engine(db_pool) -> RuleEngine:
    """RuleEngine for E2E alert evaluation."""
    from app.db.repositories.dlq_event_repo import DlqEventRepo
    from app.db.repositories.poll_run_repo import PollRunRepo

    dlq_event_repo = DlqEventRepo(db_pool)
    poll_run_repo = PollRunRepo(db_pool)

    scrape_tracker = ScrapeFailureTracker(await poll_run_repo.leading_failure_count())
    engine = RuleEngine(dlq_event_repo, scrape_tracker)
    return engine

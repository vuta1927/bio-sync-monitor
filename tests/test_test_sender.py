"""TestSender: cooldown, empty-target validation, success/failure recording."""

import pytest

from app.alerts.channels.base import ChannelSendError
from app.alerts.test_sender import TEST_MESSAGE, TestSendCooldown, TestSender


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self) -> float:
        return self.now


class FakeChannel:
    def __init__(self, fail: bool = False):
        self.fail = fail
        self.sent: list[tuple[str, str | None]] = []

    async def send(self, text: str, target_override: str | None = None) -> None:
        self.sent.append((text, target_override))
        if self.fail:
            raise ChannelSendError(400, "boom")


class FakeNotificationRepo:
    def __init__(self):
        self.rows: list[dict] = []

    async def insert(self, **kwargs) -> None:
        self.rows.append(kwargs)


async def test_successful_send_records_kind_test():
    clock = FakeClock()
    repo = FakeNotificationRepo()
    sender = TestSender(repo, clock=clock)
    channel = FakeChannel()

    result = await sender.send_test("telegram", channel, "chat-123", None, actor="admin")
    assert result.ok is True
    assert channel.sent == [(TEST_MESSAGE, "chat-123")]
    assert repo.rows[0]["kind"] == "test"
    assert repo.rows[0]["status"] == "sent"


async def test_empty_target_rejected_before_any_send():
    repo = FakeNotificationRepo()
    sender = TestSender(repo, clock=FakeClock())
    channel = FakeChannel()

    result = await sender.send_test("telegram", channel, "", None, actor="admin")
    assert result.ok is False
    assert channel.sent == []  # no HTTP call attempted
    assert repo.rows[0]["status"] == "failed"


async def test_failure_recorded_as_failed():
    repo = FakeNotificationRepo()
    sender = TestSender(repo, clock=FakeClock())
    channel = FakeChannel(fail=True)

    result = await sender.send_test("telegram", channel, "chat-123", None, actor="admin")
    assert result.ok is False
    assert repo.rows[0]["status"] == "failed"
    assert "boom" in repo.rows[0]["error"]


async def test_second_call_within_cooldown_raises():
    clock = FakeClock()
    repo = FakeNotificationRepo()
    sender = TestSender(repo, clock=clock)
    channel = FakeChannel()

    await sender.send_test("telegram", channel, "chat-123", None, actor="admin")
    clock.now += 10  # within 30s cooldown
    with pytest.raises(TestSendCooldown):
        await sender.send_test("telegram", channel, "chat-123", None, actor="admin")


async def test_cooldown_clears_after_30_seconds():
    clock = FakeClock()
    repo = FakeNotificationRepo()
    sender = TestSender(repo, clock=clock)
    channel = FakeChannel()

    await sender.send_test("telegram", channel, "chat-123", None, actor="admin")
    clock.now += 31
    result = await sender.send_test("telegram", channel, "chat-123", None, actor="admin")
    assert result.ok is True


async def test_cooldown_is_per_channel():
    clock = FakeClock()
    repo = FakeNotificationRepo()
    sender = TestSender(repo, clock=clock)
    telegram = FakeChannel()
    smtp = FakeChannel()

    await sender.send_test("telegram", telegram, "chat-123", None, actor="admin")
    # a different channel is not affected by telegram's cooldown
    result = await sender.send_test("smtp", smtp, "a@b.vn", None, actor="admin")
    assert result.ok is True

"""TelegramChannel: 200 ok, 429+retry_after honored, 4xx raises, target_override used."""

import httpx
import pytest

from app.alerts.channels.base import ChannelSendError
from app.alerts.channels.telegram_channel import TelegramChannel


class FakeSleep:
    def __init__(self):
        self.calls: list[float] = []

    async def __call__(self, seconds: float) -> None:
        self.calls.append(seconds)


def build_channel(handler, default_chat_id="default-chat", sleep=None) -> TelegramChannel:
    transport = httpx.MockTransport(handler)
    inner = httpx.AsyncClient(transport=transport, base_url="https://api.telegram.org")
    return TelegramChannel(
        "secret-token", default_chat_id, client=inner, sleep=sleep or FakeSleep()
    )


async def test_200_ok_uses_default_chat_id():
    seen = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["url"] = str(request.url)
        seen["body"] = request.read()
        return httpx.Response(200, json={"ok": True})

    channel = build_channel(handler)
    await channel.send("hello")
    assert "/bot secret-token/sendMessage".replace(" ", "") in seen["url"].replace("%20", "")
    assert b"default-chat" in seen["body"]


async def test_target_override_used_instead_of_default():
    seen = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["body"] = request.read()
        return httpx.Response(200, json={"ok": True})

    channel = build_channel(handler)
    await channel.send("hello", target_override="unsaved-chat-id")
    assert b"unsaved-chat-id" in seen["body"]
    assert b"default-chat" not in seen["body"]


async def test_429_retries_once_honoring_retry_after():
    calls = {"count": 0}
    sleeper = FakeSleep()

    def handler(request: httpx.Request) -> httpx.Response:
        calls["count"] += 1
        if calls["count"] == 1:
            return httpx.Response(429, json={"parameters": {"retry_after": 7}})
        return httpx.Response(200, json={"ok": True})

    channel = build_channel(handler, sleep=sleeper)
    await channel.send("hello")
    assert calls["count"] == 2
    assert sleeper.calls == [7.0]


async def test_429_twice_raises_after_one_retry():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(429, json={"parameters": {"retry_after": 1}})

    channel = build_channel(handler)
    with pytest.raises(ChannelSendError) as excinfo:
        await channel.send("hello")
    assert excinfo.value.status == 429


async def test_400_raises_immediately_without_retry():
    calls = {"count": 0}

    def handler(request: httpx.Request) -> httpx.Response:
        calls["count"] += 1
        return httpx.Response(400, json={"description": "bad chat id"})

    channel = build_channel(handler)
    with pytest.raises(ChannelSendError) as excinfo:
        await channel.send("hello")
    assert excinfo.value.status == 400
    assert calls["count"] == 1  # no retry for non-429 errors


async def test_network_error_wrapped():
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("refused")

    channel = build_channel(handler)
    with pytest.raises(ChannelSendError):
        await channel.send("hello")


async def test_no_chat_id_raises_without_http_call():
    calls = {"count": 0}

    def handler(request: httpx.Request) -> httpx.Response:
        calls["count"] += 1
        return httpx.Response(200, json={"ok": True})

    channel = build_channel(handler, default_chat_id="")
    with pytest.raises(ChannelSendError, match="chat id"):
        await channel.send("hello")
    assert calls["count"] == 0

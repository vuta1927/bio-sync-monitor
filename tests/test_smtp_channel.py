"""SmtpChannel: message shape, recipient resolution, target_override, error mapping."""

import pytest

from app.alerts.channels.base import ChannelSendError
from app.alerts.channels.smtp_channel import SmtpChannel


class FakeSend:
    def __init__(self, exc: Exception | None = None):
        self.exc = exc
        self.calls: list[dict] = []

    async def __call__(self, message, **kwargs):
        self.calls.append({"message": message, **kwargs})
        if self.exc is not None:
            raise self.exc


def build_channel(send_fn, default_recipients=("ops@example.com",), **overrides) -> SmtpChannel:
    kwargs = {
        "host": "smtp.example.com",
        "port": 587,
        "username": "bot",
        "password": "s3cret",
        "from_addr": "bio-queue-monitor@example.com",
        "default_recipients": list(default_recipients),
        "use_starttls": True,
        "send_fn": send_fn,
        **overrides,
    }
    return SmtpChannel(**kwargs)


async def test_send_uses_default_recipients_and_plain_html_parts():
    sender = FakeSend()
    channel = build_channel(sender)
    await channel.send("queue backlog: 5 messages, 0 consumers")

    assert len(sender.calls) == 1
    call = sender.calls[0]
    assert call["hostname"] == "smtp.example.com"
    assert call["port"] == 587
    assert call["start_tls"] is True
    message = call["message"]
    assert message["To"] == "ops@example.com"
    assert message["From"] == "bio-queue-monitor@example.com"
    parts = message.get_payload()
    assert len(parts) == 2  # plain + html alternative
    assert "queue backlog" in parts[0].get_payload(decode=True).decode("utf-8")
    assert "<pre>" in parts[1].get_payload(decode=True).decode("utf-8")


async def test_target_override_used_instead_of_default():
    sender = FakeSend()
    channel = build_channel(sender, default_recipients=["default@example.com"])
    await channel.send("hello", target_override="unsaved@example.com")

    message = sender.calls[0]["message"]
    assert message["To"] == "unsaved@example.com"


async def test_target_override_supports_comma_separated_recipients():
    sender = FakeSend()
    channel = build_channel(sender)
    await channel.send("hello", target_override="a@example.com, b@example.com")

    message = sender.calls[0]["message"]
    assert message["To"] == "a@example.com, b@example.com"


async def test_no_recipients_raises_without_calling_send_fn():
    sender = FakeSend()
    channel = build_channel(sender, default_recipients=[])
    with pytest.raises(ChannelSendError, match="recipients"):
        await channel.send("hello")
    assert sender.calls == []


async def test_smtp_exception_wrapped_as_channel_send_error():
    import aiosmtplib

    sender = FakeSend(exc=aiosmtplib.SMTPConnectError("connection refused"))
    channel = build_channel(sender)
    with pytest.raises(ChannelSendError):
        await channel.send("hello")


async def test_timeout_wrapped_as_channel_send_error():
    sender = FakeSend(exc=TimeoutError("timed out"))
    channel = build_channel(sender)
    with pytest.raises(ChannelSendError):
        await channel.send("hello")


async def test_html_body_escapes_special_characters():
    sender = FakeSend()
    channel = build_channel(sender)
    await channel.send("a < b & c > d")

    message = sender.calls[0]["message"]
    html_part = message.get_payload()[1].get_payload(decode=True).decode("utf-8")
    assert "&lt;" in html_part
    assert "&amp;" in html_part
    assert "&gt;" in html_part


async def test_username_and_password_passed_through_but_never_logged(caplog):
    sender = FakeSend()
    channel = build_channel(sender, username="bot-user", password="top-secret")
    await channel.send("hello")

    call = sender.calls[0]
    assert call["username"] == "bot-user"
    assert call["password"] == "top-secret"
    assert "top-secret" not in caplog.text

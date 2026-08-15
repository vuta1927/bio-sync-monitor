"""SMTP channel: sends the same rendered batch text as a plaintext + minimal
HTML-alternative email via aiosmtplib.

No channel-level retry beyond the injected send() call itself — the generic
1s/3s/9s transient-failure retry lives in the dispatcher, shared across
channels (see telegram_channel.py's module docstring for the same rule).
"""

import email.utils
from collections.abc import Awaitable, Callable
from email.mime.multipart import MIMEMultipart
from email.mime.text import MIMEText

import aiosmtplib

from app.alerts.channels.base import ChannelSendError

SEND_TIMEOUT_SECONDS = 15
SUBJECT = "[bio-queue-monitor] alert notification"

SendFn = Callable[..., Awaitable[None]]


class SmtpChannel:
    name = "smtp"

    def __init__(
        self,
        host: str,
        port: int,
        username: str,
        password: str,
        from_addr: str,
        default_recipients: list[str],
        use_starttls: bool = True,
        send_fn: SendFn = aiosmtplib.send,
    ):
        self._host = host
        self._port = port
        self._username = username
        self._password = password  # never logged; SecretStr at the Settings boundary
        self._from_addr = from_addr
        self._default_recipients = default_recipients
        self._use_starttls = use_starttls
        self._send_fn = send_fn

    async def send(self, text: str, target_override: str | None = None) -> None:
        recipients = _resolve_recipients(target_override, self._default_recipients)
        if not recipients:
            raise ChannelSendError(None, "no smtp recipients configured")

        message = _build_message(self._from_addr, recipients, text)
        try:
            await self._send_fn(
                message,
                hostname=self._host,
                port=self._port,
                username=self._username or None,
                password=self._password or None,
                start_tls=self._use_starttls,
                timeout=SEND_TIMEOUT_SECONDS,
            )
        except (aiosmtplib.SMTPException, OSError, TimeoutError) as exc:
            raise ChannelSendError(None, f"{exc.__class__.__name__}: {exc}") from None


def _resolve_recipients(target_override: str | None, default_recipients: list[str]) -> list[str]:
    if target_override:
        return [addr.strip() for addr in target_override.split(",") if addr.strip()]
    return default_recipients


def _build_message(from_addr: str, recipients: list[str], text: str) -> MIMEMultipart:
    message = MIMEMultipart("alternative")
    message["Subject"] = SUBJECT
    message["From"] = from_addr
    message["To"] = ", ".join(recipients)
    message["Date"] = email.utils.formatdate(localtime=True)
    message.attach(MIMEText(text, "plain", "utf-8"))
    html_body = f"<pre>{_html_escape(text)}</pre>"
    message.attach(MIMEText(html_body, "html", "utf-8"))
    return message


def _html_escape(text: str) -> str:
    return (
        text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
    )

"""Telegram Bot API channel: POST /bot{token}/sendMessage.

Only the protocol-specific 429/retry_after handling lives here (one retry).
The generic 1s/3s/9s transient-failure retry is the dispatcher's job — shared
with future channels (SMTP in phase 06), not duplicated per-channel.
"""

import asyncio
from collections.abc import Awaitable, Callable

import httpx

from app.alerts.channels.base import ChannelSendError

TELEGRAM_API_BASE = "https://api.telegram.org"


class TelegramChannel:
    name = "telegram"

    def __init__(
        self,
        bot_token: str,
        default_chat_id: str,
        client: httpx.AsyncClient | None = None,
        sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
    ):
        self._token = bot_token  # never logged; httpx INFO logging is suppressed globally
        self._default_chat_id = default_chat_id
        self._client = client or httpx.AsyncClient(
            base_url=TELEGRAM_API_BASE, timeout=10, verify=True
        )
        self._sleep = sleep

    async def aclose(self) -> None:
        await self._client.aclose()

    async def send(self, text: str, target_override: str | None = None) -> None:
        chat_id = target_override or self._default_chat_id
        if not chat_id:
            raise ChannelSendError(None, "no telegram chat id configured")
        payload = {
            "chat_id": chat_id, "text": text,
            "parse_mode": "HTML", "disable_web_page_preview": True,
        }
        for attempt in range(2):  # one retry, specifically for 429's retry_after
            try:
                response = await self._client.post(f"/bot{self._token}/sendMessage", json=payload)
            except httpx.HTTPError as exc:
                raise ChannelSendError(None, f"{exc.__class__.__name__}: {exc}") from None
            if response.status_code == 429 and attempt == 0:
                await self._sleep(_retry_after_seconds(response))
                continue
            if response.is_error:
                raise ChannelSendError(response.status_code, response.text[:200])
            return
        raise ChannelSendError(429, "rate limited after honoring retry_after")


def _retry_after_seconds(response: httpx.Response) -> float:
    try:
        return float(response.json().get("parameters", {}).get("retry_after", 1))
    except (ValueError, TypeError):
        return 1.0

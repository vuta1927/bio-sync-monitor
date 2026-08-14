"""RabbitMQ Management HTTP API client (read-only endpoints only).

Never calls /api/queues/{vhost}/{name}/get — that endpoint consumes messages.
"""

from urllib.parse import quote

import httpx

# columns= trims the per-queue payload massively (default payload is huge)
COLUMNS = ",".join(
    [
        "name",
        "vhost",
        "messages",
        "messages_ready",
        "messages_unacknowledged",
        "consumers",
        "message_stats.publish",
        "message_stats.publish_details.rate",
        "message_stats.deliver_get_details.rate",
        "message_stats.ack_details.rate",
    ]
)
PAGE_SIZE = 500


class MgmtApiError(Exception):
    def __init__(self, status: int, message: str):
        super().__init__(f"management API error ({status}): {message}")
        self.status = status


class RabbitMgmtClient:
    def __init__(
        self,
        base_url: str,
        user: str,
        password: str,
        timeout_seconds: float,
        verify_tls: bool = True,
        client: httpx.AsyncClient | None = None,
    ):
        # reused across polls → connection keep-alive
        self._client = client or httpx.AsyncClient(
            base_url=base_url,
            auth=httpx.BasicAuth(user, password),
            timeout=timeout_seconds,
            verify=verify_tls,
            headers={"accept": "application/json"},
        )

    async def aclose(self) -> None:
        await self._client.aclose()

    async def overview(self) -> dict:
        """Cheapest connectivity probe; also yields rabbitmq_version / cluster_name."""
        return await self._get_json("/api/overview")

    async def list_vhosts(self) -> list[str]:
        payload = await self._get_json("/api/vhosts", params={"columns": "name"})
        return [vhost["name"] for vhost in payload]

    async def list_queues(self, vhost: str | None = None) -> list[dict]:
        """All queues (vhost=None) or one vhost's queues. Handles pagination and both
        response shapes (bare list vs {items: [...]}). Default vhost '/' → %2F."""
        path = "/api/queues" if vhost is None else f"/api/queues/{quote(vhost, safe='')}"
        queues: list[dict] = []
        page = 1
        while True:
            payload = await self._get_json(
                path, params={"columns": COLUMNS, "page": page, "page_size": PAGE_SIZE}
            )
            if isinstance(payload, list):  # unpaginated shape
                queues.extend(payload)
                break
            queues.extend(payload.get("items", []))
            try:
                page_count = int(payload.get("page_count") or 1)
            except (TypeError, ValueError):
                page_count = 1
            if page >= page_count:
                break
            page += 1
        return queues

    async def _get_json(self, path: str, params: dict | None = None):
        try:
            response = await self._client.get(path, params=params)
        except httpx.HTTPError as exc:
            raise MgmtApiError(0, f"request failed: {exc.__class__.__name__}: {exc}") from None
        if response.status_code == 401:
            raise MgmtApiError(
                401, "authentication failed — check credentials and 'monitoring' user tag"
            )
        if response.is_error:
            raise MgmtApiError(response.status_code, response.text[:200])
        return response.json()

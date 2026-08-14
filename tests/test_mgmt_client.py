"""Management API client: encoding, pagination, response shapes, error mapping."""

import httpx
import pytest

from app.rabbitmq.mgmt_client import MgmtApiError, RabbitMgmtClient

QUEUE = {"vhost": "/", "name": "demo", "messages": 1,
         "messages_ready": 1, "messages_unacknowledged": 0, "consumers": 0}


def build_client(handler) -> RabbitMgmtClient:
    transport = httpx.MockTransport(handler)
    inner = httpx.AsyncClient(transport=transport, base_url="http://mq.test")
    return RabbitMgmtClient("http://mq.test", "u", "p", 5, client=inner)


async def test_bare_list_response_and_columns_param():
    seen = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["url"] = str(request.url)
        return httpx.Response(200, json=[QUEUE])

    client = build_client(handler)
    queues = await client.list_queues(None)
    assert queues == [QUEUE]
    assert "columns=" in seen["url"]
    assert seen["url"].startswith("http://mq.test/api/queues?")


async def test_default_vhost_is_percent_encoded():
    seen = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["path"] = request.url.raw_path.decode()
        return httpx.Response(200, json=[])

    client = build_client(handler)
    await client.list_queues("/")
    assert seen["path"].startswith("/api/queues/%2F")


async def test_paginated_response_walks_all_pages():
    calls = []

    def handler(request: httpx.Request) -> httpx.Response:
        page = int(request.url.params["page"])
        calls.append(page)
        items = [dict(QUEUE, name=f"q{page}")]
        return httpx.Response(200, json={"items": items, "page": page, "page_count": 3})

    client = build_client(handler)
    queues = await client.list_queues(None)
    assert [q["name"] for q in queues] == ["q1", "q2", "q3"]
    assert calls == [1, 2, 3]


async def test_null_page_count_treated_as_single_page():
    client = build_client(
        lambda request: httpx.Response(200, json={"items": [QUEUE], "page_count": None})
    )
    queues = await client.list_queues(None)
    assert queues == [QUEUE]


async def test_401_maps_to_credentials_hint():
    client = build_client(lambda request: httpx.Response(401, text="unauthorized"))
    with pytest.raises(MgmtApiError, match="monitoring"):
        await client.overview()


async def test_5xx_raises_with_status_and_short_body():
    client = build_client(lambda request: httpx.Response(500, text="boom" * 200))
    with pytest.raises(MgmtApiError, match="500") as excinfo:
        await client.overview()
    assert len(str(excinfo.value)) < 300  # body truncated


async def test_network_error_wrapped():
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("refused")

    client = build_client(handler)
    with pytest.raises(MgmtApiError, match="request failed"):
        await client.overview()

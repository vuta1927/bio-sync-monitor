"""Integration tests: RabbitMgmtClient parses real RabbitMQ Management API responses."""

import pytest


@pytest.mark.integration
async def test_mgmt_client_overview_parses_real_response(rabbitmq_client):
    """RabbitMgmtClient.overview() should parse the real RabbitMQ response."""
    overview = await rabbitmq_client.overview()

    assert "rabbitmq_version" in overview
    assert overview["rabbitmq_version"] is not None
    assert isinstance(overview["rabbitmq_version"], str)
    assert "cluster_name" in overview


@pytest.mark.integration
async def test_mgmt_client_list_queues_parses_real_response(rabbitmq_client, rabbitmq_http_client):
    """RabbitMgmtClient.list_queues() should parse real queue data from RabbitMQ."""
    # Declare a test queue via HTTP API so we have something to list
    test_queue_name = "itest.q"
    await rabbitmq_http_client.put(
        f"http://localhost:15672/api/queues/%2F/{test_queue_name}",
        json={
            "durable": False,
            "auto_delete": True,
        },
    )

    try:
        # List queues via the client (returns list of dicts, not QueueSample)
        queues = await rabbitmq_client.list_queues("/")

        # Verify the test queue is in the list and has the expected fields
        test_queue = next((q for q in queues if q.get("name") == test_queue_name), None)
        assert test_queue is not None, f"Test queue {test_queue_name} not found in list"

        # Verify queue dict has core fields from real API response
        assert isinstance(test_queue, dict)
        assert test_queue.get("name") == test_queue_name
        assert test_queue.get("vhost") == "/"
        # New queues may have null/missing values for message stats, but the structure is valid
    finally:
        # Cleanup: delete test queue
        await rabbitmq_http_client.delete(
            f"http://localhost:15672/api/queues/%2F/{test_queue_name}"
        )


@pytest.mark.integration
async def test_mgmt_client_handles_dlq_queue(rabbitmq_client, rabbitmq_http_client):
    """RabbitMgmtClient should correctly return queues from the API."""
    test_dlq = "itest.dlq"

    # Declare a queue matching DLQ pattern
    await rabbitmq_http_client.put(
        f"http://localhost:15672/api/queues/%2F/{test_dlq}",
        json={
            "durable": False,
            "auto_delete": True,
        },
    )

    try:
        queues = await rabbitmq_client.list_queues("/")
        dlq_queue = next((q for q in queues if q.get("name") == test_dlq), None)
        assert dlq_queue is not None, f"Queue {test_dlq} not found in list"
        assert isinstance(dlq_queue, dict)
    finally:
        await rabbitmq_http_client.delete(f"http://localhost:15672/api/queues/%2F/{test_dlq}")

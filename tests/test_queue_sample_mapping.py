"""Defensive mapping from Management API payloads to QueueSample."""

from app.rabbitmq.queue_sample import from_api


def test_full_payload():
    raw = {
        "vhost": "/etc", "name": "etc.orders",
        "messages": 12, "messages_ready": 10, "messages_unacknowledged": 2, "consumers": 3,
        "message_stats": {
            "publish": 1500,
            "publish_details": {"rate": 5.5},
            "deliver_get_details": {"rate": 5.4},
            "ack_details": {"rate": 5.3},
        },
    }
    s = from_api(raw)
    assert (s.vhost, s.name) == ("/etc", "etc.orders")
    assert (s.messages, s.messages_ready, s.messages_unacked, s.consumers) == (12, 10, 2, 3)
    assert (s.publish_rate, s.deliver_rate, s.ack_rate) == (5.5, 5.4, 5.3)
    assert s.publish_total == 1500


def test_missing_message_stats_entirely():
    # queue with no traffic since node start has no message_stats key at all
    s = from_api({"vhost": "/", "name": "quiet", "messages": 0,
                  "messages_ready": 0, "messages_unacknowledged": 0, "consumers": 1})
    assert s.publish_total is None
    assert (s.publish_rate, s.deliver_rate, s.ack_rate) == (0.0, 0.0, 0.0)


def test_partial_message_stats():
    s = from_api({"vhost": "/", "name": "partial", "messages": 1, "messages_ready": 1,
                  "messages_unacknowledged": 0, "consumers": 0,
                  "message_stats": {"publish": 7}})  # no *_details rates
    assert s.publish_total == 7
    assert s.publish_rate == 0.0


def test_missing_counts_default_to_zero():
    s = from_api({"vhost": "/", "name": "sparse"})
    assert (s.messages, s.messages_ready, s.messages_unacked, s.consumers) == (0, 0, 0, 0)


def test_explicit_nulls_do_not_crash():
    # RabbitMQ emits nulls for queues on down/unsynced nodes
    s = from_api({"vhost": "/", "name": "down-node", "messages": None,
                  "messages_ready": None, "messages_unacknowledged": None,
                  "consumers": None,
                  "message_stats": {"publish": None, "publish_details": {"rate": None}}})
    assert (s.messages, s.messages_ready, s.messages_unacked, s.consumers) == (0, 0, 0, 0)
    assert s.publish_total is None
    assert s.publish_rate == 0.0

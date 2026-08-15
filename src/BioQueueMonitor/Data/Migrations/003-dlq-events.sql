-- Audit log of DLQ arrivals: one row per detected batch of new messages.

CREATE TABLE dlq_events (
  id             bigserial PRIMARY KEY,
  ts             timestamptz NOT NULL,
  vhost          text NOT NULL,
  queue          text NOT NULL,
  delta          bigint NOT NULL CHECK (delta > 0),
  total_messages bigint NOT NULL,
  detect_method  text NOT NULL   -- 'publish_counter' | 'depth_delta'
);
CREATE INDEX idx_dlq_events_ts ON dlq_events (ts DESC);
CREATE INDEX idx_dlq_events_queue_ts ON dlq_events (vhost, queue, ts DESC);

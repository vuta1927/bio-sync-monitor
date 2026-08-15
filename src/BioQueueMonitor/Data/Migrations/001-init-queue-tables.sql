-- Queue snapshot history, durable per-queue state, and poll cycle outcomes.

CREATE TABLE queue_snapshots (
  id               bigserial PRIMARY KEY,
  ts               timestamptz NOT NULL,
  vhost            text NOT NULL,
  queue            text NOT NULL,
  messages         bigint NOT NULL,
  messages_ready   bigint NOT NULL,
  messages_unacked bigint NOT NULL,
  consumers        int NOT NULL,
  publish_rate     double precision NOT NULL DEFAULT 0,
  deliver_rate     double precision NOT NULL DEFAULT 0,
  ack_rate         double precision NOT NULL DEFAULT 0,
  is_dlq           boolean NOT NULL DEFAULT false
);
CREATE INDEX idx_queue_snapshots_queue_ts ON queue_snapshots (vhost, queue, ts DESC);
CREATE INDEX idx_queue_snapshots_ts ON queue_snapshots (ts);

-- Last observed value per queue. Persisted (not in-memory) so a restart neither
-- re-fires DLQ events for old messages nor silently misses new ones.
CREATE TABLE queue_state (
  vhost            text NOT NULL,
  queue            text NOT NULL,
  last_ts          timestamptz NOT NULL,
  messages         bigint NOT NULL,
  messages_ready   bigint NOT NULL,
  messages_unacked bigint NOT NULL,
  consumers        int NOT NULL,
  publish_total    bigint,          -- NULL when message_stats absent (no traffic since node start)
  is_dlq           boolean NOT NULL DEFAULT false,
  PRIMARY KEY (vhost, queue)
);

CREATE TABLE poll_runs (
  id          bigserial PRIMARY KEY,
  ts          timestamptz NOT NULL,
  ok          boolean NOT NULL,
  duration_ms int NOT NULL,
  queue_count int NOT NULL DEFAULT 0,
  error       text
);
CREATE INDEX idx_poll_runs_ts ON poll_runs (ts DESC);

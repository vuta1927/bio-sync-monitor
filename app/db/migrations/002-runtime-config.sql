-- Runtime (non-secret) config overlay + per-queue rule overrides.
-- Secrets are NEVER stored here: the RuntimeConfig model has no secret fields.

CREATE TABLE app_config (
  id         smallint PRIMARY KEY DEFAULT 1 CHECK (id = 1),  -- single row, enforced
  data       jsonb NOT NULL,
  version    int NOT NULL DEFAULT 1,                          -- optimistic concurrency
  updated_at timestamptz NOT NULL DEFAULT now(),
  updated_by text NOT NULL DEFAULT 'seed'
);

CREATE TABLE queue_rule_overrides (
  id             bigserial PRIMARY KEY,
  vhost          text,                          -- NULL = any vhost
  queue_pattern  text NOT NULL,                 -- glob or exact name, e.g. 'ops.*'
  rule           text,                          -- NULL = all rules
  alerts_enabled boolean NOT NULL DEFAULT true,
  params         jsonb NOT NULL DEFAULT '{}'::jsonb,  -- e.g. {"for_minutes": 2}
  note           text,
  updated_at     timestamptz NOT NULL DEFAULT now(),
  updated_by     text
);
CREATE INDEX idx_queue_rule_overrides_pattern ON queue_rule_overrides (queue_pattern);

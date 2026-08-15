-- Durable alert lifecycle (pending/firing/resolved) + notification dispatch audit log.

CREATE TABLE alerts (
  id                bigserial PRIMARY KEY,
  dedup_key         text NOT NULL,
  rule              text NOT NULL,
  vhost             text,
  queue             text,
  state             text NOT NULL,               -- pending | firing | resolved
  severity          text NOT NULL DEFAULT 'warning',
  first_seen        timestamptz NOT NULL,
  started_at        timestamptz,                 -- entered firing
  last_seen         timestamptz NOT NULL,        -- last cycle condition was true
  resolved_at       timestamptz,
  last_notified_at  timestamptz,
  notify_count      int NOT NULL DEFAULT 0,
  event_total       bigint NOT NULL DEFAULT 0,   -- accumulated DLQ delta
  labels            jsonb NOT NULL DEFAULT '{}'::jsonb,
  annotations       jsonb NOT NULL DEFAULT '{}'::jsonb
);
-- at most one non-resolved alert per dedup key, enforced by the DB
CREATE UNIQUE INDEX alerts_active_key ON alerts (dedup_key) WHERE state <> 'resolved';
CREATE INDEX idx_alerts_state_last_seen ON alerts (state, last_seen DESC);
CREATE INDEX idx_alerts_rule_first_seen ON alerts (rule, first_seen DESC);

CREATE TABLE alert_notifications (
  id         bigserial PRIMARY KEY,
  ts         timestamptz NOT NULL,
  channel    text NOT NULL,               -- telegram | email
  kind       text NOT NULL,               -- batch | test
  alert_ids  bigint[] NOT NULL,           -- empty array for test sends
  status     text NOT NULL,               -- sent | failed
  error      text,
  preview    text                         -- first 500 chars of the rendered message
);
CREATE INDEX idx_alert_notifications_ts ON alert_notifications (ts DESC);
CREATE INDEX idx_alert_notifications_channel_kind_ts ON alert_notifications (channel, kind, ts DESC);

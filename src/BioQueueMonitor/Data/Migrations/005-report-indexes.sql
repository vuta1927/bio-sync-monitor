-- Report indexes + queue_state rate columns (phase 05).
--
-- dlq_events and alert_notifications already have suitable indexes from
-- migrations 003/004 (btree prefix matching covers queue-only / channel-only
-- filters against their composite indexes) — only alerts needs a new one.
CREATE INDEX idx_alerts_first_seen ON alerts (first_seen DESC);

-- queue_state (phase 02) stores counts but not rates — the Queues page needs
-- publish/deliver rate columns and reads queue_state (O(queues), not
-- O(history) via queue_snapshots), so the rates need to live here too.
ALTER TABLE queue_state
  ADD COLUMN publish_rate double precision NOT NULL DEFAULT 0,
  ADD COLUMN deliver_rate double precision NOT NULL DEFAULT 0,
  ADD COLUMN ack_rate double precision NOT NULL DEFAULT 0;

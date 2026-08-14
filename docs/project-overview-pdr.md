# bio-queue-monitor — Project Overview / PDR

**Updated:** 2026-08-14 · Phase 6 (complete)

## Problem

Data syncs between Cloud ETC and a seaport site through RabbitMQ (shovel plugin, port→cloud). Failures show up as: queues accumulating messages with no consumer, and messages landing in DLQs. Ops has no visibility and no alerting.

## Solution

Self-coded monitor service polling the **cloud RabbitMQ Management HTTP API**:

- Track per queue: ready/unacked messages, consumer count, rates
- Rule: messages ready > 0 with 0 consumers sustained N minutes → alert
- Rule: new message arrives in a DLQ → record audit event + alert
- Alerts: Telegram + SMTP — dedup, batch window, repeat interval, resolved notices, per-channel concurrent send
- Web dashboard: overview, queues, DLQ event log, alert history, reports, runtime Config screen (live edits, no restart)
- Storage: PostgreSQL (snapshots, events, alerts, runtime config, audit trail)
- Deployment: Docker multi-stage build, docker-compose, Postgres container or external managed, reverse proxy TLS required

## Non-goals

- No monitoring of the port-site broker or shovel status (explicit scope cut by user)
- No third-party monitoring stack (Prometheus/Grafana/Datadog)
- No HA / multi-tenant / multi-cluster support

## Design references

- Mockups (approved): `plans/260814-1051-rabbitmq-cloud-queue-monitor/visuals/dashboard-mockups.html`
- Plan: `plans/260814-1051-rabbitmq-cloud-queue-monitor/plan.md`
- Research: `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md`

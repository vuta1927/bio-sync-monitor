# bio-queue-monitor — Project Overview / PDR

**Updated:** 2026-08-14 · Phase 1

## Problem

Data syncs between Cloud ETC and a seaport site through RabbitMQ (shovel plugin, port→cloud). Failures show up as: queues accumulating messages with no consumer, and messages landing in DLQs. Ops has no visibility and no alerting.

## Solution

Self-coded monitor service polling the **cloud RabbitMQ Management HTTP API**:

- Track per queue: ready/unacked messages, consumer count, rates
- Rule: messages ready > 0 with 0 consumers sustained N minutes → alert
- Rule: new message arrives in a DLQ → record audit event + alert
- Alerts: Telegram (phase 1), email/SMTP (later) — dedup, batch window, repeat interval, resolved notices
- Web dashboard: overview, queues, DLQ event log, alert history, reports, config screen
- Storage: PostgreSQL (snapshots, events, alerts, runtime config)

## Non-goals

- No monitoring of the port-site broker or shovel status (explicit scope cut by user)
- No third-party monitoring stack (Prometheus/Grafana/Datadog)
- No HA / multi-tenant / multi-cluster support

## Design references

- Mockups (approved): `plans/260814-1051-rabbitmq-cloud-queue-monitor/visuals/dashboard-mockups.html`
- Plan: `plans/260814-1051-rabbitmq-cloud-queue-monitor/plan.md`
- Research: `plans/reports/research-260814-1051-rabbitmq-cross-site-sync-monitoring.md`

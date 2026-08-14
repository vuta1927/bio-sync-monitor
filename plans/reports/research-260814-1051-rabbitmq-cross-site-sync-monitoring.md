# Research Report: Monitoring đồng bộ dữ liệu RabbitMQ giữa Cloud ETC ↔ Cảng (Shovel plugin)

- **Date:** 2026-08-14 10:51 (+07)
- **Method:** WebSearch (5 queries), official docs + community sources
- **Context:** 2 site nối VPN site-to-site; cloud = RabbitMQ cluster, cảng = RabbitMQ single node; sync qua **Shovel plugin**; connection chỉ mở chiều **cảng → cloud**

## Executive Summary

Yêu cầu monitor gồm 4 nhóm: (1) trạng thái shovel/sync, (2) queue có message nhưng không có consumer, (3) DLQ nhận message mới → ghi nhận event, (4) alert Telegram/email có dedup + batch, kèm dashboard/báo cáo.

**Kết luận chính:** Stack chuẩn Prometheus + Grafana + Alertmanager cover được ~70% (queue metrics, consumer count, alert dedup/batch), nhưng có 2 lỗ hổng buộc phải viết custom:
1. **Shovel status KHÔNG được expose qua Prometheus plugin** — phải poll Management API `/api/shovels` hoặc `rabbitmqctl shovel_status --formatter=json`.
2. **DLQ "event ghi nhận từng lần có message vào"** là event-log, không phải metric — Prometheus chỉ thấy counter tăng, không lưu chi tiết message/thời điểm dạng audit log.

Ngoài ra ràng buộc **network chỉ mở chiều cảng → cloud** nghĩa là Prometheus đặt ở cloud KHÔNG scrape được RabbitMQ ở cảng. Bắt buộc có **agent chạy tại cảng, push data lên cloud** (remote_write hoặc push qua HTTP/queue riêng).

**Khuyến nghị:** Custom monitor service nhẹ (repo này — `bio-queue-monitor`) theo mô hình agent-tại-cảng + collector-tại-cloud, dùng Management HTTP API làm nguồn data chính; alert engine tự viết (dedup key + cooldown + batch window); dashboard tự build hoặc Grafana đọc từ Postgres. Chi tiết ở phần Recommendations.

## Key Findings

### 1. Nguồn data monitoring

| Nguồn | Cung cấp | Ghi chú |
|---|---|---|
| **Management HTTP API** (port 15672) | `/api/queues/{vhost}/{name}`: `messages`, `messages_ready`, `messages_unacknowledged`, `consumers`, message rates | Basic auth, JSON, poll đơn giản — phù hợp custom poller |
| **`/api/shovels`** (cần bật `rabbitmq_shovel_management`) | Trạng thái từng shovel: running/terminated, node, timestamp | **Cách duy nhất lấy shovel status qua HTTP** |
| **`rabbitmqctl shovel_status --formatter=json`** | Tương tự, qua CLI | Fallback nếu không bật plugin management cho shovel |
| **Prometheus plugin** (`rabbitmq_prometheus`, RabbitMQ 3.8+) | Node/connection/queue metrics; per-queue chi tiết qua `/metrics/detailed` (prefix `rabbitmq_detailed_`) | Per-queue metrics mặc định TẮT (overhead); **không có shovel metrics** |
| **kbudde/rabbitmq_exporter** (unofficial) | Per-queue granular metrics, filter được | Đọc từ Management API, deploy như sidecar |

Metric quan trọng cho yêu cầu "queue có message nhưng không ai consume":
- `rabbitmq_queue_consumers == 0` AND `rabbitmq_queue_messages_ready > 0` (kéo dài X phút)
- Hoặc từ Management API: `consumers == 0 && messages_ready > 0`

DLQ detection: theo dõi delta `messages` hoặc `message_stats.publish_details` của queue tên `*.dlq` / `*-dead-letter` — mỗi lần tăng → ghi event (timestamp, queue, count, optional: peek message qua `/api/queues/{vhost}/{name}/get` — cẩn thận vì get sẽ requeue/ack).

### 2. Ràng buộc network topology (điểm quyết định kiến trúc)

- Shovel chạy ở **cảng** (source), push lên cloud → shovel status chỉ đọc được từ node cảng.
- Connection chỉ mở cảng → cloud ⇒ **cloud không thể chủ động scrape/poll cảng**.
- Giải pháp: **agent tại cảng** poll local RabbitMQ (localhost:15672) rồi push kết quả lên cloud. Kênh push có thể:
  - a) HTTP POST tới collector API ở cloud (đơn giản nhất), hoặc
  - b) Prometheus agent-mode/Grafana Alloy `remote_write` lên Prometheus cloud, hoặc
  - c) Publish vào chính 1 queue monitoring trên cloud RabbitMQ (dogfooding — nhưng nếu MQ chết thì mất luôn kênh monitoring, **không khuyến nghị làm kênh duy nhất**).
- Cần **heartbeat**: nếu agent cảng không push trong N phút → alert "mất liên lạc site cảng" (cover luôn case VPN down).

### 3. Alert dedup / batch

Alertmanager (nếu dùng Prometheus stack) có sẵn đầy đủ:
- `group_by: [alertname, site, queue]`, `group_wait: 30s`, `group_interval: 5m`, `repeat_interval: 4h` → gom alert theo batch, chống spam, chống trùng.
- Native Telegram receiver + email (SMTP) receiver, silence/inhibition rules.

Nếu tự viết alert engine (custom service), pattern chuẩn:
- **Dedup key** = `(rule, site, queue)`; alert đang active thì không gửi lại, chỉ gửi khi resolve hoặc hết `repeat_interval`.
- **Batch window**: gom alert phát sinh trong 30–60s thành 1 message duy nhất (list các queue lỗi).
- **Cooldown/repeat**: alert chưa resolve thì nhắc lại mỗi 4–6h, không nhắc liên tục.
- **State machine**: `pending → firing → resolved`, có `for: 5m` (phải vi phạm liên tục X phút mới bắn) để tránh flapping.

### 4. Dashboard & báo cáo

- **Grafana + Prometheus**: có sẵn official RabbitMQ dashboards, nhanh nhất nếu đi stack chuẩn. Nhưng báo cáo phân tích dạng "DLQ event log, lịch sử sự cố theo ngày/tuần" thì Prometheus (TSDB) không phù hợp lưu event chi tiết.
- **Custom dashboard + Postgres**: lưu snapshot metrics + event log (DLQ events, alert history, shovel state changes) vào Postgres → dashboard web tự build (hoặc Grafana datasource Postgres) → báo cáo tuần/tháng query thẳng SQL. Phù hợp yêu cầu "báo cáo phân tích".
- Tham khảo: RabbitScout (Next.js dashboard OSS đọc Management API) — có thể lấy ý tưởng UI nhưng không có alerting/reporting.

## Comparative Analysis

| Tiêu chí | A. Prometheus/Grafana/Alertmanager thuần | B. Custom service (repo này) | C. Hybrid (custom collector + Grafana) |
|---|---|---|---|
| Queue/consumer metrics | ✅ có sẵn | ✅ poll Mgmt API | ✅ |
| Shovel status | ❌ phải viết exporter riêng | ✅ poll `/api/shovels` | ✅ |
| DLQ event log (audit) | ❌ chỉ counter | ✅ lưu Postgres | ✅ |
| Cross-site (chỉ chiều cảng→cloud) | ⚠️ cần agent-mode remote_write | ✅ agent push HTTP | ✅ |
| Alert dedup/batch Telegram+email | ✅ Alertmanager có sẵn | ⚠️ tự viết (~vài trăm LOC) | ✅ dùng Alertmanager hoặc tự viết |
| Báo cáo phân tích lịch sử | ⚠️ hạn chế (TSDB retention) | ✅ SQL tự do | ✅ |
| Ops overhead | 4 components (Prom, AM, Grafana, exporter) ×2 site | 1 service + 1 agent + Postgres | trung bình |
| Effort ban đầu | thấp-trung bình | trung bình | trung bình-cao |

**Nhận định thẳng:** yêu cầu của bạn (DLQ event log + shovel status + báo cáo phân tích + network 1 chiều) khiến stack Prometheus thuần phải "vá" 3 chỗ. Với quy mô 2 site và số queue hữu hạn, **phương án B (custom, KISS)** là hợp lý nhất — đúng mục đích repo `bio-queue-monitor`. Nếu đội đã vận hành sẵn Prometheus/Grafana thì chọn C.

## Implementation Recommendations (Phương án B)

### Kiến trúc

```
┌── SITE CẢNG ──────────────────┐         ┌── CLOUD ETC ──────────────────────────┐
│  RabbitMQ (single node)       │  VPN    │  RabbitMQ cluster                     │
│  + shovel → cloud             │ ─────►  │                                       │
│                               │  (chỉ   │  ┌─ bio-queue-monitor (collector) ─┐  │
│  ┌─ monitor-agent ─────────┐  │  chiều  │  │ - REST ingest (nhận từ agent)   │  │
│  │ poll localhost:15672    │  │  lên)   │  │ - poll cloud RabbitMQ Mgmt API  │  │
│  │ /api/queues /api/shovels│──┼─HTTPS──►│  │ - rule engine (0-consumer, DLQ, │  │
│  │ push snapshot 30-60s    │  │         │  │   shovel down, agent heartbeat) │  │
│  └─────────────────────────┘  │         │  │ - alert engine (dedup+batch)    │  │
└───────────────────────────────┘         │  │   → Telegram / Email            │  │
                                          │  │ - Postgres (metrics + events)   │  │
                                          │  │ - Dashboard web + reports       │  │
                                          │  └─────────────────────────────────┘  │
                                          └───────────────────────────────────────┘
```

### Thành phần

1. **monitor-agent (cảng):** script/service nhỏ, mỗi 30–60s poll Management API local → POST snapshot JSON (queues + shovels + node health) lên collector qua HTTPS (token auth). Retry + buffer local khi mất mạng.
2. **collector (cloud):** nhận snapshot từ agent; đồng thời tự poll cluster cloud. Lưu Postgres: bảng `queue_snapshots`, `dlq_events`, `shovel_state_changes`, `alerts`.
3. **Rule engine:** chạy mỗi chu kỳ:
   - `consumers == 0 && messages_ready > 0` kéo dài ≥ N phút → alert.
   - DLQ: `messages` tăng so với snapshot trước → insert `dlq_events` + alert.
   - Shovel state ≠ running → alert.
   - Agent cảng miss heartbeat ≥ M phút → alert "site cảng mất liên lạc / VPN down".
4. **Alert engine:** dedup key `(rule, site, queue)`; batch window 60s gom thành 1 tin Telegram/email; repeat 4h nếu chưa resolve; gửi tin "resolved" khi hết lỗi.
5. **Dashboard:** web UI (hoặc Grafana → Postgres): tổng quan 2 site, queue table, DLQ event timeline, alert history, báo cáo tuần/tháng.

### Common Pitfalls

- Đừng dùng `/api/queues/{vhost}/{name}/get` để "đọc" DLQ message định kỳ — API này lấy message ra khỏi queue (ack/requeue), có side effect. Chỉ đếm + lưu metadata; nếu cần nội dung message thì cân nhắc kỹ requeue mode.
- Prometheus plugin `/metrics/detailed` overhead cao khi nhiều queue — nếu dùng thì filter family cần thiết.
- Shovel tự restart sau delay khi fail — alert nên có `for` duration để không bắn khi shovel flap ngắn.
- Alert khi VPN down: cả 2 loại alert (queue cảng + shovel) sẽ mất data đồng thời → cần inhibition: khi "agent mất liên lạc" firing thì suppress các alert con của site cảng, tránh dồn 1 đống alert trùng nguyên nhân.
- Telegram Bot API rate limit ~20 msg/phút/group — batch window giải quyết luôn việc này.

## Resources & References

### Official Documentation
- [RabbitMQ Monitoring](https://www.rabbitmq.com/docs/monitoring)
- [RabbitMQ Shovel Plugin](https://www.rabbitmq.com/docs/shovel)
- [RabbitMQ Prometheus](https://www.rabbitmq.com/docs/prometheus) | [plugin README](https://github.com/rabbitmq/rabbitmq-server/blob/main/deps/rabbitmq_prometheus/README.md)
- [RabbitMQ Management Plugin / HTTP API](https://www.rabbitmq.com/docs/management)
- [RabbitMQ Reliability Guide](https://www.rabbitmq.com/docs/reliability)
- [Prometheus Alertmanager](https://prometheus.io/docs/alerting/latest/alertmanager/) | [config docs](https://github.com/prometheus/alertmanager/blob/main/docs/alertmanager.md)

### Community / Guides
- [RabbitMQ Per Queue Monitoring (hodovi.cc)](https://hodovi.cc/blog/rabbitmq-per-queue-monitoring/)
- [Per-queue metrics discussion — rabbitmq-server #3468](https://github.com/rabbitmq/rabbitmq-server/discussions/3468)
- [kbudde/rabbitmq_exporter](https://hub.docker.com/r/kbudde/rabbitmq-exporter)
- [RabbitMQ Shovel message transfer guide (OneUptime)](https://oneuptime.com/blog/post/2026-02-09-rabbitmq-shovel-message-transfer/view)
- [Monitor RabbitMQ with Prometheus (OneUptime)](https://oneuptime.com/blog/post/2026-01-24-monitor-rabbitmq-prometheus/view)
- [Alertmanager routing/grouping (Last9)](https://last9.io/blog/prometheus-alertmanager/)
- [Effective Alerting with Alertmanager (Better Stack)](https://betterstack.com/community/guides/monitoring/prometheus-alertmanager/)
- [RabbitScout — OSS RabbitMQ dashboard](https://github.com/Ralve-org/RabbitScout)
- [RabbitMQ Monitoring & Alerting best practices (DrDroid)](https://drdroid.io/engineering-tools/rabbitmq-monitoring-alerting-best-practices)
- [Observing RabbitMQ (Last9)](https://last9.io/blog/observing-rabbitmq/)

## Next Steps

1. Chốt phương án (B recommended; C nếu đã có Prometheus/Grafana vận hành sẵn).
2. Chốt tech stack collector/agent (Python FastAPI hoặc Go — agent cần chạy được trên server cảng).
3. Inventory: danh sách queue + DLQ naming convention, số lượng shovel, vhost.
4. Chốt ngưỡng: N phút cho 0-consumer, M phút heartbeat, batch window, repeat interval.
5. Tạo plan chi tiết (`/plan`) → implement theo phase: agent → collector+rules → alerting → dashboard → reports.

## Unresolved Questions

1. Server cảng cho phép cài agent gì (Docker? bare Python/Go binary? OS gì)?
2. Naming convention DLQ hiện tại (`*.dlq`? `dlx.*`?) — cần để auto-discover.
3. Có bao nhiêu queue/shovel cần monitor (ảnh hưởng poll interval + chọn detailed metrics)?
4. DLQ event có cần lưu **nội dung** message không, hay chỉ metadata (count, time)? Lưu nội dung có side effect với Management API get.
5. Đội đã có sẵn Prometheus/Grafana chưa? (quyết định B vs C)
6. Kênh alert chính thức: Telegram group nào, SMTP server nội bộ hay dịch vụ ngoài?
7. Dashboard cần auth/SSO không, ai là người xem (ops, quản lý)?

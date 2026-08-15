// Queue table refresh / sort / filter — no framework, no CDN dependency.

function escapeHtml(s) {
  return String(s).replace(/[&<>"']/g, (c) => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;",
  }[c]));
}

function renderQueueRow(q) {
  const stuck = !q.is_dlq && q.consumers === 0 && q.messages_ready > 0;
  const typeCell = q.is_dlq
    ? '<span class="pill info"><span class="d"></span>DLQ</span>'
    : '<span class="pill muted">queue</span>';
  let statusCell = '<span class="pill ok"><span class="d"></span>Bình thường</span>';
  if (stuck) statusCell = '<span class="pill crit"><span class="d"></span>0 consumer</span>';
  else if (q.is_dlq && q.messages > 0) statusCell = `<span class="pill warn"><span class="d"></span>có tồn (${q.messages})</span>`;
  const style = stuck ? 'style="color:var(--crit);font-weight:700"' : "";
  return `<tr>
    <td><div class="qname">${escapeHtml(q.queue)}</div><div class="vhost">${escapeHtml(q.vhost)}</div></td>
    <td>${typeCell}</td><td>${statusCell}</td>
    <td class="num" ${style}>${q.messages_ready}</td>
    <td class="num">${q.messages_unacked}</td>
    <td class="num" ${style}>${q.consumers}</td>
    <td class="num">${q.publish_rate.toFixed(1)}</td>
    <td class="num">${q.deliver_rate.toFixed(1)}</td>
  </tr>`;
}

let latestQueues = [];

function renderQueueTable(queues) {
  const tbody = document.querySelector("#queue-table tbody");
  if (!tbody) return;
  tbody.innerHTML = queues.length
    ? queues.map(renderQueueRow).join("")
    : '<tr><td colspan="8" style="text-align:center;color:var(--text-3);padding:24px">Chưa có dữ liệu</td></tr>';
}

function startAutoRefresh(url) {
  async function tick() {
    try {
      const res = await fetch(url);
      if (!res.ok) return;
      const data = await res.json();
      latestQueues = data.queues || [];
      renderQueueTable(applyQueueFilter(latestQueues));
    } catch (e) { /* transient network error — next tick retries */ }
  }
  tick();
  setInterval(tick, 15000);
}

let queueFilterText = "";
function applyQueueFilter(queues) {
  if (!queueFilterText) return queues;
  const needle = queueFilterText.toLowerCase();
  return queues.filter((q) => q.queue.toLowerCase().includes(needle));
}
function filterQueueTable(value) {
  queueFilterText = value;
  renderQueueTable(applyQueueFilter(latestQueues));
}

function enableSort(tableId) {
  const table = document.getElementById(tableId);
  if (!table) return;
  let sortKey = null, sortAsc = true;
  table.querySelectorAll("th[data-sort]").forEach((th) => {
    th.style.cursor = "pointer";
    th.addEventListener("click", () => {
      const key = th.dataset.sort;
      sortAsc = sortKey === key ? !sortAsc : true;
      sortKey = key;
      const sorted = [...(latestQueues.length ? latestQueues : [])].sort((a, b) => {
        const av = a[key], bv = b[key];
        const cmp = typeof av === "string" ? av.localeCompare(bv) : av - bv;
        return sortAsc ? cmp : -cmp;
      });
      renderQueueTable(applyQueueFilter(sorted));
    });
  });
}

async function pollNow() {
  const btn = document.getElementById("poll-now-btn");
  if (btn) btn.disabled = true;
  try {
    const res = await fetch("/api/poll-now", { method: "POST" });
    if (res.status === 409) { alert("Đang có 1 lượt poll khác chạy, thử lại sau."); return; }
    const data = await res.json();
    if (!data.ok) alert("Poll thất bại: " + (data.error || "unknown"));
    location.reload();
  } finally {
    if (btn) btn.disabled = false;
  }
}

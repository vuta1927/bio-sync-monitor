// Config screen: dirty-tracking save bar, debounced matched-queues preview,
// test-connection / test-message buttons, override CRUD.

const root = document.getElementById("config-root");
const initialCfg = JSON.parse(root.dataset.cfg);
let currentVersion = parseInt(root.dataset.version, 10);
const dirty = new Set();

function fieldValue(el) {
  const type = el.dataset.type;
  if (type === "list") return el.value.split(",").map((s) => s.trim()).filter(Boolean);
  if (type === "int") return parseInt(el.value, 10) || 0;
  return el.value;
}

function sameValue(a, b) {
  if (Array.isArray(a) || Array.isArray(b)) return JSON.stringify(a) === JSON.stringify(b);
  return a === b;
}

function markDirty(field, value) {
  if (sameValue(value, initialCfg[field])) dirty.delete(field);
  else dirty.add(field);
  updateSaveBar();
}

function updateSaveBar() {
  const bar = document.getElementById("save-bar");
  document.getElementById("unsaved-count").textContent = dirty.size
    ? `● Có ${dirty.size} thay đổi chưa lưu` : "";
  bar.classList.toggle("hidden", dirty.size === 0);
}

document.querySelectorAll(".cfg-field").forEach((el) => {
  el.addEventListener("input", () => {
    markDirty(el.dataset.field, fieldValue(el));
    if (["vhosts", "include_patterns", "exclude_patterns", "dlq_patterns"].includes(el.dataset.field)) {
      debouncedPreview();
    }
  });
});

document.querySelectorAll(".cfg-toggle").forEach((el) => {
  el.addEventListener("click", () => {
    el.classList.toggle("on");
    markDirty(el.dataset.field, el.classList.contains("on"));
    if (el.dataset.field === "auto_discover") debouncedPreview();
  });
});

let previewTimer = null;
function debouncedPreview() {
  clearTimeout(previewTimer);
  previewTimer = setTimeout(runPreview, 500);
}

async function runPreview() {
  const body = {
    vhosts: formValue("vhosts"), auto_discover: formValue("auto_discover"),
    include_patterns: formValue("include_patterns"), exclude_patterns: formValue("exclude_patterns"),
    dlq_patterns: formValue("dlq_patterns"),
  };
  const res = await fetch("/api/config/preview-matches", {
    method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body),
  });
  const data = await res.json();
  document.getElementById("preview-text").textContent =
    `Với cấu hình hiện tại: khớp ${data.matched} queue (${data.normal} thường + ${data.dlq} DLQ) · ${data.excluded} bị loại`;
}
runPreview();

function formValue(field) {
  const toggle = document.querySelector(`.cfg-toggle[data-field="${field}"]`);
  if (toggle) return toggle.classList.contains("on");
  const el = document.querySelector(`.cfg-field[data-field="${field}"]`);
  return el ? fieldValue(el) : initialCfg[field];
}

document.getElementById("discard-btn").addEventListener("click", () => location.reload());

document.getElementById("save-btn").addEventListener("click", async () => {
  const data = {};
  dirty.forEach((field) => { data[field] = formValue(field); });
  const errorBox = document.getElementById("save-error");
  errorBox.textContent = "";
  const res = await fetch("/api/config", {
    method: "PUT", headers: { "content-type": "application/json" },
    body: JSON.stringify({ data, version: currentVersion }),
  });
  if (res.status === 409) {
    errorBox.textContent = "Cấu hình đã bị sửa bởi người khác — tải lại trang để lấy bản mới nhất.";
    return;
  }
  if (res.status === 422) {
    const body = await res.json();
    errorBox.textContent = JSON.stringify(body.detail);
    return;
  }
  const body = await res.json();
  currentVersion = body.version;
  Object.assign(initialCfg, data);
  dirty.clear();
  updateSaveBar();
  location.reload();
});

document.getElementById("test-connection-btn").addEventListener("click", async (e) => {
  e.target.disabled = true;
  const resultEl = document.getElementById("test-connection-result");
  resultEl.textContent = "…";
  try {
    const res = await fetch("/api/config/test-connection", { method: "POST" });
    const data = await res.json();
    resultEl.className = data.ok ? "pill ok" : "pill crit";
    resultEl.textContent = data.ok ? `OK · ${data.latency_ms}ms` : (data.error || "lỗi");
  } finally {
    e.target.disabled = false;
  }
});

document.getElementById("test-telegram-btn").addEventListener("click", async (e) => {
  e.target.disabled = true;
  const resultEl = document.getElementById("test-telegram-result");
  const chatId = document.querySelector('.cfg-field[data-field="telegram_chat_id"]').value;
  try {
    const res = await fetch("/api/config/test-message", {
      method: "POST", headers: { "content-type": "application/json" },
      body: JSON.stringify({ channel: "telegram", target_override: chatId }),
    });
    if (res.status === 429) { resultEl.textContent = "Đang chờ (thử lại sau)"; return; }
    const data = await res.json();
    resultEl.textContent = data.ok ? "Đã gửi ✓" : (data.error || "lỗi");
  } finally {
    e.target.disabled = false;
  }
});

document.getElementById("test-smtp-btn").addEventListener("click", async (e) => {
  e.target.disabled = true;
  const resultEl = document.getElementById("test-smtp-result");
  const recipients = document.querySelector('.cfg-field[data-field="smtp_recipients"]').value;
  try {
    const res = await fetch("/api/config/test-message", {
      method: "POST", headers: { "content-type": "application/json" },
      body: JSON.stringify({ channel: "smtp", target_override: recipients }),
    });
    if (res.status === 429) { resultEl.textContent = "Đang chờ (thử lại sau)"; return; }
    const data = await res.json();
    resultEl.textContent = data.ok ? "Đã gửi ✓" : (data.error || "lỗi");
  } finally {
    e.target.disabled = false;
  }
});

document.getElementById("add-override-btn").addEventListener("click", async () => {
  const pattern = document.getElementById("new-override-pattern").value.trim();
  if (!pattern) return;
  const body = {
    queue_pattern: pattern,
    rule: document.getElementById("new-override-rule").value || null,
    alerts_enabled: document.getElementById("new-override-enabled").checked,
    note: document.getElementById("new-override-note").value || null,
    params: {},
  };
  await fetch("/api/config/overrides", {
    method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body),
  });
  location.reload();
});

async function deleteOverride(id) {
  if (!confirm("Xóa override này?")) return;
  await fetch(`/api/config/overrides/${id}`, { method: "DELETE" });
  location.reload();
}

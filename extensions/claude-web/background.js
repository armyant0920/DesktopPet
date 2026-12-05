// DesktopPet：把 claude.ai 分頁的狀態轉給本機的 DesktopPet（http://127.0.0.1:47213），
// 並在你點寵物時把那個分頁切到前面。只連到 127.0.0.1（這台電腦），不會送到其他地方。
"use strict";

const DEFAULT_PORT = 47213;
let polling = false;

async function port() {
  const { port } = await chrome.storage.local.get("port");
  return Number(port) > 0 ? Number(port) : DEFAULT_PORT;
}

// 和 DesktopPet 的 SignalPayloads.Web 一樣的 key
function keyOf(payload, tabId) {
  return payload.conversation ? "web:" + String(payload.conversation).trim().slice(0, 80) : "web:tab" + tabId;
}

async function remember(key, tabId, windowId) {
  const { tabs = {} } = await chrome.storage.session.get("tabs");
  tabs[key] = { tabId, windowId };
  await chrome.storage.session.set({ tabs });
}

async function focus(key) {
  const { tabs = {} } = await chrome.storage.session.get("tabs");
  const t = tabs[key];
  if (!t) return;
  try {
    await chrome.tabs.update(t.tabId, { active: true });
    await chrome.windows.update(t.windowId, { focused: true });
  } catch (e) {
    // 分頁已經關掉了
  }
}

async function call(method, path, body) {
  const res = await fetch(`http://127.0.0.1:${await port()}${path}`, {
    method,
    headers: body ? { "Content-Type": "application/json" } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  });
  return res.ok ? res.json() : null;
}

// 你點了寵物 → DesktopPet 要求切到某個分頁：活著的時候每 1.5 秒問一次
async function poll() {
  if (polling) return;
  polling = true;
  try {
    for (let i = 0; i < 40; i++) { // 大約一分鐘；有新的回報會再開始
      const r = await call("GET", "/v1/web/commands").catch(() => null);
      if (r && Array.isArray(r.focus)) for (const key of r.focus) await focus(key);
      await new Promise(ok => setTimeout(ok, 1500));
    }
  } finally {
    polling = false;
  }
}

chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg || msg.type !== "report" || !sender.tab) return false;
  const tab = sender.tab;
  const payload = { ...msg.payload, tab: tab.id };
  const key = keyOf(payload, tab.id);
  (async () => {
    await remember(key, tab.id, tab.windowId);
    const r = await call("POST", "/v1/web", payload).catch(() => null);
    await chrome.storage.session.set({ connected: !!r, lastReport: Date.now() });
    if (r && r.focus) await focus(key);
    reply({ ok: !!r });
  })();
  poll();
  return true;
});

// 保險：每 30 秒醒來一次看看有沒有要切換的分頁
chrome.alarms.create("desktoppet-poll", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(a => { if (a.name === "desktoppet-poll") poll(); });

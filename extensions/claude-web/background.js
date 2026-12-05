// DesktopPet 寵物小秘書（瀏覽器擴充功能）：只連到這台電腦上的 DesktopPet（http://127.0.0.1:47213），不會送到其他地方。
// 1. claude.ai：把每個對話的狀態轉給寵物（content.js 回報），你點寵物時把那個分頁切到前面。
// 2. 下載：下載超過幾秒的檔案，下載完成（或失敗）時叫你；點寵物 = 打開下載的資料夾。
// 3. 盯網頁上的東西：你在網頁上點選一個元素（價格、數量、狀態…），每隔幾分鐘（需要的話先重新整理）讀一次，
//    變了（或符合你設的條件）就叫你；點寵物 = 切到那個網頁。
"use strict";

const DEFAULT_PORT = 47213;
let polling = false;
const sleep = ms => new Promise(ok => setTimeout(ok, ms));

async function port() {
  const { port } = await chrome.storage.local.get("port");
  return Number(port) > 0 ? Number(port) : DEFAULT_PORT;
}

async function call(method, path, body) {
  const res = await fetch(`http://127.0.0.1:${await port()}${path}`, {
    method,
    headers: body ? { "Content-Type": "application/json" } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  });
  return res.ok ? res.json() : null;
}

async function watchReport(body) {
  const r = await call("POST", "/v1/watch", body).catch(() => null);
  if (r) poll();
  return r;
}

// ───────── claude.ai ─────────

// 和 DesktopPet 的 SignalPayloads.Web 一樣的 key
function keyOf(payload, tabId) {
  return payload.conversation ? "web:" + String(payload.conversation).trim().slice(0, 80) : "web:tab" + tabId;
}

async function remember(key, tabId, windowId) {
  const { tabs = {} } = await chrome.storage.session.get("tabs");
  tabs[key] = { tabId, windowId };
  await chrome.storage.session.set({ tabs });
}

async function activate(tabId, windowId) {
  await chrome.tabs.update(tabId, { active: true });
  await chrome.windows.update(windowId, { focused: true });
}

// 你點了寵物：切到那個分頁（盯哨：切到盯著的網頁、打開下載的資料夾）
async function focus(key) {
  try {
    if (key.startsWith("watch:dl-")) {
      chrome.downloads.show(Number(key.slice("watch:dl-".length)));
      return;
    }
    if (key.startsWith("watch:")) {
      const w = (await getWatches()).find(x => "watch:" + x.id === key);
      if (!w) return;
      const tab = await findTab(w.url);
      if (tab) await activate(tab.id, tab.windowId);
      else await chrome.tabs.create({ url: w.url, active: true });
      return;
    }
    const { tabs = {} } = await chrome.storage.session.get("tabs");
    const t = tabs[key];
    if (t) await activate(t.tabId, t.windowId);
  } catch (e) {
    // 分頁已經關掉了
  }
}

// 你點了寵物 → DesktopPet 要求切到某個分頁：活著的時候每 1.5 秒問一次
async function poll() {
  if (polling) return;
  polling = true;
  try {
    for (let i = 0; i < 40; i++) { // 大約一分鐘；有新的回報會再開始
      const r = await call("GET", "/v1/web/commands").catch(() => null);
      if (r && Array.isArray(r.focus)) for (const key of r.focus) await focus(key);
      await sleep(1500);
    }
  } finally {
    polling = false;
  }
}

// ───────── 下載 ─────────

const DL_MIN_MS = 3000; // 一下子就下載完的（圖片、小檔案）不吵你
let dlLoop = false;

async function downloadsOn() {
  const { downloads } = await chrome.storage.local.get("downloads");
  return downloads !== false;
}

function fileName(d) {
  const f = d.filename || d.finalUrl || d.url || "";
  return f.split(/[\\/]/).filter(Boolean).pop()?.split("?")[0] || "下載";
}

function sizeText(n) {
  if (!(n > 0)) return "";
  const u = ["B", "KB", "MB", "GB"];
  let i = 0;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return (i ? n.toFixed(1) : n) + " " + u[i];
}

async function reported() {
  const { dlReported = {} } = await chrome.storage.session.get("dlReported");
  return dlReported;
}

// 下載中：每 2 秒回報一次進度（超過 3 秒的才回報）
async function trackDownloads() {
  if (dlLoop) return;
  dlLoop = true;
  try {
    for (;;) {
      const items = await chrome.downloads.search({ state: "in_progress" });
      if (!items.length) break;
      if (await downloadsOn()) {
        const seen = await reported();
        for (const d of items) {
          if (Date.now() - Date.parse(d.startTime) < DL_MIN_MS || d.paused) continue;
          seen[d.id] = true;
          const progress = d.totalBytes > 0 ? d.bytesReceived / d.totalBytes : undefined;
          await watchReport({
            watch: "dl-" + d.id, title: fileName(d), state: "working", progress,
            text: d.totalBytes > 0 ? `下載中 ${sizeText(d.bytesReceived)} / ${sizeText(d.totalBytes)}` : `下載中 ${sizeText(d.bytesReceived)}`,
          });
        }
        await chrome.storage.session.set({ dlReported: seen });
      }
      await sleep(2000);
    }
  } finally {
    dlLoop = false;
  }
}

chrome.downloads.onCreated.addListener(() => trackDownloads());

chrome.downloads.onChanged.addListener(async delta => {
  if (!delta.state) return;
  const [d] = await chrome.downloads.search({ id: delta.id });
  if (!d) return;
  const seen = await reported();
  const was = !!seen[d.id];
  delete seen[d.id];
  await chrome.storage.session.set({ dlReported: seen });
  if (!(await downloadsOn())) return;
  const watch = "dl-" + d.id;
  if (delta.state.current === "complete") {
    if (was) await watchReport({ watch, title: fileName(d), state: "done", text: "下載完成：" + fileName(d), detail: d.filename });
  } else if (delta.state.current === "interrupted") {
    if (d.error === "USER_CANCELED") {
      if (was) await watchReport({ watch, ended: true });
    } else {
      await watchReport({ watch, title: fileName(d), state: "failed", text: "下載失敗：" + fileName(d), detail: `${d.url}\n原因：${d.error}` });
    }
  }
});

// ───────── 盯網頁上的東西 ─────────

async function getWatches() {
  const { watches = [] } = await chrome.storage.local.get("watches");
  return watches;
}

async function saveWatches(list) {
  await chrome.storage.local.set({ watches: list });
}

async function updateWatch(id, change) {
  const list = await getWatches();
  const w = list.find(x => x.id === id);
  if (!w) return null;
  Object.assign(w, change);
  await saveWatches(list);
  return w;
}

function sameUrl(a, b) {
  try {
    const x = new URL(a), y = new URL(b);
    x.hash = y.hash = "";
    return x.href === y.href;
  } catch (e) {
    return a === b;
  }
}

async function findTab(url) {
  let origin;
  try { origin = new URL(url).origin; } catch (e) { return null; }
  const tabs = await chrome.tabs.query({ url: origin + "/*" }).catch(() => []);
  return tabs.find(t => t.url && sameUrl(t.url, url)) || null;
}

function waitLoaded(tabId, timeoutMs) {
  return new Promise(resolve => {
    let timer;
    const listener = (id, info) => { if (id === tabId && info.status === "complete") done(true); };
    const done = ok => { chrome.tabs.onUpdated.removeListener(listener); clearTimeout(timer); resolve(ok); };
    chrome.tabs.onUpdated.addListener(listener);
    timer = setTimeout(() => done(false), timeoutMs);
  });
}

// 在網頁裡執行：讀出元素的文字（找不到 = null）
function readElement(selector) {
  const el = document.querySelector(selector);
  if (!el) return null;
  return (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim().slice(0, 2000);
}

async function readTab(tabId, selector) {
  // 有些網頁載入完才用程式把內容畫出來：找不到的話多等幾次
  for (let i = 0; i < 4; i++) {
    const [res] = await chrome.scripting.executeScript({ target: { tabId }, func: readElement, args: [selector] }).catch(() => [null]);
    const text = res ? res.result : null;
    if (text !== null && text !== undefined && text !== "") return text;
    await sleep(1500);
  }
  return null;
}

/** 正在看的分頁（焦點視窗裡選中的那個）：不重新整理，免得打斷你。 */
async function isViewed(tab) {
  if (!tab.active) return false;
  const win = await chrome.windows.get(tab.windowId).catch(() => null);
  return !!(win && win.focused);
}

/** 讀一次盯著的東西：有開著的分頁就用它（不在看的話先重新整理），沒有就在背景開一個、讀完關掉。 */
async function readWatch(w) {
  let tab = await findTab(w.url);
  let opened = false;
  if (!tab) {
    tab = await chrome.tabs.create({ url: w.url, active: false });
    opened = true;
    await waitLoaded(tab.id, 30000);
  } else if (tab.discarded || (w.reload !== false && !(await isViewed(tab)))) {
    // 被瀏覽器丟掉的分頁（記憶體不夠、睡眠中）讀不到東西：沒勾重新整理也要先載入
    const loaded = waitLoaded(tab.id, 30000);
    await chrome.tabs.reload(tab.id);
    await loaded;
  }
  try {
    await sleep(1500);
    return await readTab(tab.id, w.selector);
  } finally {
    if (opened) await chrome.tabs.remove(tab.id).catch(() => {});
  }
}

/** 文字裡的第一個數字（1,280.5 → 1280.5）；沒有 = null。 */
function numberIn(text) {
  const m = String(text ?? "").match(/-?\d[\d,]*(\.\d+)?/);
  if (!m) return null;
  const n = Number(m[0].replace(/,/g, ""));
  return Number.isFinite(n) ? n : null;
}

/** 這次的值要不要叫你（和上次比）。 */
function triggered(cond, before, now) {
  const type = cond?.type || "changed";
  const v = cond?.value;
  if (before === undefined || before === null) return false; // 第一次：記下來就好
  const a = numberIn(before), b = numberIn(now);
  switch (type) {
    case "up": return a !== null && b !== null && b > a;
    case "down": return a !== null && b !== null && b < a;
    case "below": { const t = Number(v); return b !== null && b < t && !(a !== null && a < t); }
    case "above": { const t = Number(v); return b !== null && b > t && !(a !== null && a > t); }
    case "contains": return !!v && now.includes(v) && !before.includes(v);
    default: return now !== before;
  }
}

function condText(cond) {
  switch (cond?.type) {
    case "up": return "數字變大時";
    case "down": return "數字變小時";
    case "below": return `數字低於 ${cond.value} 時`;
    case "above": return `數字高於 ${cond.value} 時`;
    case "contains": return `出現「${cond.value}」時`;
    default: return "內容變了就";
  }
}

const short = s => (s.length > 30 ? s.slice(0, 30) + "…" : s);
let checking = false;

/** 檢查一個盯哨，回傳讀到的值（找不到 = null）。 */
async function checkWatch(id) {
  const w = (await getWatches()).find(x => x.id === id);
  if (!w) return null;
  const now = Date.now();
  const text = await readWatch(w).catch(() => null);
  const interval = Math.max(1, Number(w.intervalMin) || 5) * 60000;
  if (text === null) {
    const fails = (w.fails || 0) + 1;
    await updateWatch(id, { fails, lastCheck: now, nextAt: now + interval });
    if (fails === 3) {
      await watchReport({
        watch: id, title: w.name, state: "failed", text: "找不到要盯的東西（網頁改版了，或要重新登入？）",
        detail: `${w.name}\n${w.url}\n\n連續 3 次都找不到：${w.selector}`,
      });
    }
    return null;
  }
  const before = w.last;
  await updateWatch(id, { last: text, lastCheck: now, nextAt: now + interval, fails: 0 });
  if (triggered(w.cond, before, text)) {
    await watchReport({
      watch: id, title: w.name, state: "done", text: `${short(before)} → ${short(text)}`,
      detail: `${w.name}（${condText(w.cond)}叫你）\n${w.url}\n\n之前：${before}\n現在：${text}`,
    });
  }
  return text;
}

async function checkDue() {
  if (checking) return;
  checking = true;
  try {
    for (const w of await getWatches()) {
      if ((w.nextAt || 0) <= Date.now()) await checkWatch(w.id);
    }
  } finally {
    checking = false;
  }
}

// ───────── 訊息（content.js、picker.js、popup） ─────────

chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg) return false;
  if (msg.type === "report" && sender.tab) {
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
  }
  if (msg.type === "watch-add" && msg.watch) {
    (async () => {
      const w = msg.watch;
      const list = await getWatches();
      const id = "el-" + Date.now().toString(36);
      const interval = Math.max(1, Number(w.intervalMin) || 5);
      list.push({
        id, url: String(w.url), selector: String(w.selector), name: String(w.name || "網頁").slice(0, 60),
        intervalMin: interval, reload: w.reload !== false, cond: w.cond || { type: "changed" },
        last: w.text ?? null, lastCheck: Date.now(), nextAt: Date.now() + interval * 60000, fails: 0,
      });
      await saveWatches(list);
      reply({ ok: true, id });
    })();
    return true;
  }
  if (msg.type === "watch-remove") {
    (async () => {
      await saveWatches((await getWatches()).filter(x => x.id !== msg.id));
      await watchReport({ watch: msg.id, ended: true });
      reply({ ok: true });
    })();
    return true;
  }
  if (msg.type === "watch-check") {
    checkWatch(msg.id).then(text => reply({ ok: true, text }));
    return true;
  }
  return false;
});

// 保險：每 30 秒醒來看看有沒有要切換的分頁；每分鐘看看哪個盯哨到時間了
chrome.alarms.create("desktoppet-poll", { periodInMinutes: 0.5 });
chrome.alarms.create("desktoppet-watch", { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener(a => {
  if (a.name === "desktoppet-poll") poll();
  if (a.name === "desktoppet-watch") checkDue();
});

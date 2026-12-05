// DesktopPet 寵物小秘書（瀏覽器擴充功能）：只連到這台電腦上的 DesktopPet（http://127.0.0.1:47213），不會送到其他地方。
// 1. claude.ai：把每個對話的狀態轉給寵物（content.js 回報），你點寵物時把那個分頁切到前面。
// 2. 下載：下載超過幾秒的檔案，下載完成（或失敗）時叫你；點寵物 = 打開下載的資料夾。
// 3. 盯網頁上的東西：你在網頁上點選一個元素（價格、數量、聊天訊息…）。即時：網頁開著時一變就叫你；
//    定時：每隔幾分鐘（需要的話先重新整理）讀一次。變了（或符合你設的條件）就叫你；點寵物 = 切到那個網頁。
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

/**
 * 分頁所在的瀏覽器視窗（位置、大小；分頁是那個視窗目前顯示的分頁時再加上標題）：
 * DesktopPet 用它找出是哪個視窗，讓工作中的寵物站到那個視窗上。最小化、全螢幕、找不到 = undefined。
 */
async function placeOf(tab) {
  try {
    if (!tab || !(tab.windowId >= 0)) return undefined;
    const w = await chrome.windows.get(tab.windowId);
    if (!w || w.type !== "normal" || w.state === "minimized" || w.state === "fullscreen") return undefined;
    const place = { left: w.left, top: w.top, width: w.width, height: w.height };
    if (tab.active && tab.title) place.title = tab.title;
    return place;
  } catch (e) {
    return undefined;
  }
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
// 兩種看法：
// - 即時（live）：網頁自己會更新（聊天、儀表板）。在開著的分頁裡放一個小觀察者（liveWatch），
//   網頁一變就讀一次，變了馬上告訴寵物；另外每分鐘再讀一次當作保險。分頁沒開時暫停，不會自己開分頁。
// - 定時：每 N 分鐘讀一次（可以先重新整理）；分頁沒開時在背景開一下、讀完關掉（不勾「分頁關掉時也在背景看」的話暫停）。
// 暫停（paused）的盯哨什麼都不做：觀察者拿掉、不讀、不叫；繼續之後第一次讀到的值只記下（resync），之後才比較。

async function getWatches() {
  const { watches = [] } = await chrome.storage.local.get("watches");
  return watches;
}

async function saveWatches(list) {
  await chrome.storage.local.set({ watches: list });
}

// 盯哨的資料一次只讓一件事改（即時的回報可能同時從好幾個分頁來）
let chain = Promise.resolve();
function serial(fn) {
  const p = chain.then(fn, fn);
  chain = p.catch(() => {});
  return p;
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

/** 同一個網頁：網址一樣（# 後面不算），或同一個網站的同一個路徑（? 後面不算，聊天網頁換對象時常常只改這裡）。 */
function samePage(a, b) {
  if (sameUrl(a, b)) return true;
  try {
    const x = new URL(a), y = new URL(b);
    return x.origin === y.origin && x.pathname === y.pathname;
  } catch (e) {
    return false;
  }
}

async function tabsOf(url) {
  let origin;
  try { origin = new URL(url).origin; } catch (e) { return []; }
  const tabs = await chrome.tabs.query({ url: origin + "/*" }).catch(() => []);
  return tabs.filter(t => t.url && samePage(t.url, url)).sort((a, b) => (sameUrl(b.url, url) ? 1 : 0) - (sameUrl(a.url, url) ? 1 : 0));
}

async function findTab(url) {
  return (await tabsOf(url))[0] || null;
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
  let el = null;
  try { el = document.querySelector(selector); } catch (e) { return null; }
  if (!el) return null;
  return (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim().slice(0, 2000);
}

// 在網頁裡執行（即時盯哨）：網頁一變（DOM 改變）就讀一次要盯的東西，變了就告訴擴充功能。
// 可以重複放：只會有一個觀察者，盯哨清單換成新的。網頁剛載入的前幾秒是「暖身」：記下來但不叫你
// （很多網頁先畫出「載入中」才換成真的內容）。
function liveWatch(items) {
  const st = window.__desktoppetLive || (window.__desktoppetLive = { items: {}, obs: null, timer: 0 });
  const old = st.items;
  st.items = {};
  for (const it of items) st.items[it.id] = { selector: it.selector, last: old[it.id] ? old[it.id].last : undefined };
  const read = sel => {
    let el = null;
    try { el = document.querySelector(sel); } catch (e) { return null; }
    return el ? (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim().slice(0, 2000) : null;
  };
  const stop = () => {
    if (st.obs) st.obs.disconnect();
    st.obs = null;
    if (window.__desktoppetLive === st) delete window.__desktoppetLive;
  };
  const scan = () => {
    st.timer = 0;
    if (!chrome.runtime || !chrome.runtime.id) return stop(); // 擴充功能重新載入了：舊的觀察者退休
    for (const [id, it] of Object.entries(st.items)) {
      const v = read(it.selector);
      if (v === null || v === "" || v === it.last) continue;
      it.last = v;
      const settle = performance.now() < 5000;
      try {
        chrome.runtime.sendMessage({ type: "watch-live", id, text: v, settle }).catch(() => { it.last = undefined; });
      } catch (e) {
        return stop();
      }
    }
  };
  if (!st.obs) {
    st.obs = new MutationObserver(() => { if (!st.timer) st.timer = setTimeout(scan, 300); });
    st.obs.observe(document.documentElement, { subtree: true, childList: true, characterData: true });
  }
  if (!Object.keys(st.items).length) stop();
  else scan();
  return true;
}

/**
 * 把即時盯哨放進開著的分頁（只放進 onlyTab 那個分頁，或全部）。回傳有找到分頁的盯哨 id。
 * clear：那個分頁沒有要盯的東西了，也要通知它（拿掉盯哨時，讓觀察者退休）。
 */
async function armLive(onlyTab, clear = false) {
  const live = (await getWatches()).filter(w => w.live && !w.paused);
  const perTab = new Map();
  const found = new Set();
  for (const w of live) {
    for (const t of await tabsOf(w.url)) {
      if (onlyTab !== undefined && t.id !== onlyTab) continue;
      found.add(w.id);
      if (t.discarded || t.status !== "complete") continue;
      if (!perTab.has(t.id)) perTab.set(t.id, []);
      perTab.get(t.id).push({ id: w.id, selector: w.selector });
    }
  }
  // 拿掉盯哨時，那個分頁的觀察者也要更新（清單變空就退休）
  if (clear && onlyTab !== undefined && !perTab.has(onlyTab)) perTab.set(onlyTab, []);
  for (const [tabId, items] of perTab) {
    await chrome.scripting.executeScript({ target: { tabId }, func: liveWatch, args: [items] }).catch(() => {});
  }
  if (onlyTab === undefined) {
    await serial(async () => {
      const list = await getWatches();
      let changed = false;
      for (const w of list) {
        if (!w.live || w.paused) continue;
        const away = !found.has(w.id);
        if (!!w.away !== away) { w.away = away; changed = true; }
      }
      if (changed) await saveWatches(list);
    });
  }
  return found;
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

/** 正在看的分頁（焦點視窗裡選中的那個）：不重新整理，免得打斷你；變了也不用叫你，你已經看到了。 */
async function isViewed(tab) {
  if (!tab || !tab.active) return false;
  const win = await chrome.windows.get(tab.windowId).catch(() => null);
  return !!(win && win.focused);
}

/**
 * 讀一次盯著的東西。
 * 定時：有開著的分頁就用它（不在看的話先重新整理），沒有就在背景開一個、讀完關掉。
 * 即時：只讀開著的分頁（不重新整理、不開新分頁）；分頁沒開 = { away: true }。
 */
async function readWatch(w) {
  let tab = await findTab(w.url);
  let opened = false;
  if (w.live) {
    if (!tab) return { away: true };
    if (tab.discarded) {
      // 被瀏覽器丟掉的分頁（記憶體不夠、睡眠中）讀不到東西：先載入
      const loaded = waitLoaded(tab.id, 30000);
      await chrome.tabs.reload(tab.id);
      await loaded;
      await sleep(5000); // 等網頁畫好；觀察者會在 tabs.onUpdated 時放進去
    } else if (tab.status !== "complete") {
      return { away: false, text: null, loading: true };
    }
    return { tab, text: await readTab(tab.id, w.selector) };
  }
  if (!tab) {
    if (w.background === false) return { away: true }; // 分頁關掉時不在背景看
    tab = await chrome.tabs.create({ url: w.url, active: false });
    opened = true;
    await waitLoaded(tab.id, 30000);
  } else if (tab.discarded || (w.reload !== false && !(await isViewed(tab)))) {
    const loaded = waitLoaded(tab.id, 30000);
    await chrome.tabs.reload(tab.id);
    await loaded;
  }
  try {
    await sleep(1500);
    return { tab: opened ? null : tab, text: await readTab(tab.id, w.selector) };
  } finally {
    if (opened) await chrome.tabs.remove(tab.id).catch(() => {});
  }
}

// ── 比較：什麼樣的變化要叫你 ──

// 「只有時間、日期變了不算」：比較之前先拿掉這些（聊天清單的「16:42」→「昨天」、「3 分鐘前」…）
const TIME_PATTERNS = [
  /(上午|下午|早上|中午|晚上|凌晨)?\s*\d{1,2}:\d{2}(:\d{2})?\s*(AM|PM|am|pm)?/g,
  /\d{4}[\/\-.年]\d{1,2}[\/\-.月]\d{1,2}日?/g,
  /\d{1,2}月\d{1,2}日/g,
  /\d+\s*(秒鐘|秒|分鐘|分|小時|天|週|周|個月|年)前/g,
  /剛剛|剛才|昨天|今天|前天|星期[一二三四五六日天]|禮拜[一二三四五六日天]|週[一二三四五六日]|周[一二三四五六日]/g,
  /\b(\d+\s*(s|sec|secs|seconds?|m|min|mins|minutes?|h|hr|hrs|hours?|d|days?)\s+ago|yesterday|today|just now)\b/gi,
];

function comparable(text, w) {
  let t = String(text ?? "");
  if (w.ignoreTime !== false) for (const re of TIME_PATTERNS) t = t.replace(re, " ");
  return t.replace(/\s+/g, " ").trim();
}

/** 文字裡的第一個數字（1,280.5 → 1280.5）；沒有 = null。 */
function numberIn(text) {
  const m = String(text ?? "").match(/-?\d[\d,]*(\.\d+)?/);
  if (!m) return null;
  const n = Number(m[0].replace(/,/g, ""));
  return Number.isFinite(n) ? n : null;
}

/** 這次的值要不要叫你（和上次比）。 */
function triggered(w, beforeRaw, nowRaw) {
  if (beforeRaw === undefined || beforeRaw === null) return false; // 第一次：記下來就好
  const cond = w.cond || {};
  const v = cond.value;
  const before = comparable(beforeRaw, w), now = comparable(nowRaw, w);
  if ((w.ignoreWords || []).some(word => word && String(nowRaw).includes(word))) return false;
  const a = numberIn(before), b = numberIn(now);
  switch (cond.type || "changed") {
    case "up": return a !== null && b !== null && b > a;
    case "down": return a !== null && b !== null && b < a;
    case "below": { const t = Number(v); return b !== null && b < t && !(a !== null && a < t); }
    case "above": { const t = Number(v); return b !== null && b > t && !(a !== null && a > t); }
    case "contains": return !!v && nowRaw.includes(v) && !beforeRaw.includes(v);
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

const short = (s, n = 30) => (s.length > n ? s.slice(0, n) + "…" : s);

/** 頭上要顯示的一句話：數字的條件寫「之前 → 現在」；其他的直接顯示新的內容（太長的話只顯示變了的那一段）。 */
function newsText(w, before, now) {
  const type = w.cond?.type || "changed";
  if (type === "up" || type === "down" || type === "below" || type === "above") return `${short(before)} → ${short(now)}`;
  if (now.length <= 120) return now;
  let i = 0;
  while (i < before.length && i < now.length && before[i] === now[i]) i++;
  let j = 0;
  while (j < before.length - i && j < now.length - i && before[before.length - 1 - j] === now[now.length - 1 - j]) j++;
  const part = now.slice(Math.max(0, i - 10), now.length - j).trim();
  return short(part || now, 120);
}

function petFields(w) {
  return { pet: w.pet || "", quiet: !!w.quiet };
}

/** 讀到一個新的值：記下來，符合條件就叫你。 */
async function gotValue(id, text, opts = {}) {
  return serial(async () => {
    const list = await getWatches();
    const w = list.find(x => x.id === id);
    if (!w || w.paused) return; // 暫停了：晚到的回報也不算
    const now = Date.now();
    const before = w.last;
    const resync = !!w.resync;
    delete w.resync;
    w.last = text;
    w.lastCheck = now;
    w.fails = 0;
    w.away = false;
    if (opts.live) w.liveAt = now;
    await saveWatches(list);
    if (opts.settle || resync || !triggered(w, before, text)) return;
    // 你正在看著那個分頁：已經看到了，不用叫
    if (opts.tab && (await isViewed(opts.tab))) return;
    await watchReport({
      watch: id, title: w.name, state: "done", text: newsText(w, before, text), ...petFields(w), place: await placeOf(opts.tab),
      detail: `${w.name}（${condText(w.cond)}叫你）\n${w.url}\n\n之前：${before}\n現在：${text}`,
    });
  });
}

let checking = false;

/** 檢查一個盯哨，回傳讀到的值（找不到 = null）。 */
async function checkWatch(id) {
  const w = (await getWatches()).find(x => x.id === id);
  if (!w || w.paused) return null;
  const now = Date.now();
  const interval = (w.live ? 1 : Math.max(1, Number(w.intervalMin) || 5)) * 60000;
  const r = await readWatch(w).catch(() => ({ text: null }));
  if (r.away || r.loading) {
    await serial(() => updateWatch(id, { away: !!r.away, nextAt: now + interval }));
    return null;
  }
  if (r.text === null) {
    // 即時盯哨的分頁換到別的網址了：不算找不到
    const elsewhere = w.live && r.tab && !sameUrl(r.tab.url, w.url);
    const fails = elsewhere ? w.fails || 0 : (w.fails || 0) + 1;
    await serial(() => updateWatch(id, { fails, lastCheck: now, nextAt: now + interval }));
    if (fails === 3 && !elsewhere) {
      await watchReport({
        watch: id, title: w.name, state: "failed", text: "找不到要盯的東西（網頁改版了，或要重新登入？）", ...petFields(w), place: await placeOf(r.tab),
        detail: `${w.name}\n${w.url}\n\n連續 3 次都找不到：${w.selector}`,
      });
    }
    return null;
  }
  await serial(() => updateWatch(id, { nextAt: now + interval }));
  await gotValue(id, r.text, { tab: r.tab });
  return r.text;
}

async function checkDue() {
  if (checking) return;
  checking = true;
  try {
    await armLive();
    for (const w of await getWatches()) {
      if (!w.paused && (w.nextAt || 0) <= Date.now()) await checkWatch(w.id);
    }
  } finally {
    checking = false;
  }
}

/** picker 送來的設定 → 存起來的盯哨（edit = 原本的，改設定時保留讀過的值）。 */
function makeWatch(w, edit) {
  const live = !!w.live;
  const interval = Math.max(1, Number(w.intervalMin) || 5); // 即時的話保險每分鐘讀一次，這個留給切回定時用
  const next = (live ? 1 : interval) * 60000;
  const words = (Array.isArray(w.ignoreWords) ? w.ignoreWords : String(w.ignoreWords || "").split(/[,，、]/))
    .map(x => String(x).trim()).filter(Boolean).slice(0, 20);
  const sameTarget = edit && edit.selector === String(w.selector);
  return {
    id: edit ? edit.id : "el-" + Date.now().toString(36),
    url: String(w.url), selector: String(w.selector), name: String(w.name || "網頁").slice(0, 60),
    live, intervalMin: interval, reload: !live && w.reload !== false, background: w.background !== false,
    cond: w.cond || { type: "changed" }, paused: !!(edit && edit.paused),
    ignoreTime: w.ignoreTime !== false, ignoreWords: words,
    pet: String(w.pet || ""), petName: String(w.petName || ""), quiet: !!w.quiet,
    last: sameTarget ? edit.last : w.text ?? null, lastCheck: Date.now(), nextAt: Date.now() + next, fails: 0,
  };
}

/** 暫停／繼續一個盯哨。暫停時寵物放下這份工作；繼續時重新記下現在的值（暫停期間的變化不叫你）。 */
async function pauseWatch(id, paused) {
  const w = await serial(() => updateWatch(id, paused
    ? { paused: true, away: false }
    : { paused: false, resync: true, fails: 0, nextAt: Date.now() }));
  if (!w) return;
  for (const t of await tabsOf(w.url)) await armLive(t.id, true);
  if (paused) await watchReport({ watch: id, ended: true });
  else if (!w.live) checkWatch(id); // 定時的馬上讀一次，記下現在的值（不等它讀完）
}

/** 改設定：切到（或打開）盯著的網頁，放進選取工具並填好原本的設定。 */
async function editWatch(id) {
  const w = (await getWatches()).find(x => x.id === id);
  if (!w) return;
  let tab = await findTab(w.url);
  if (tab) {
    await activate(tab.id, tab.windowId);
    if (tab.discarded || tab.status !== "complete") {
      if (tab.discarded) await chrome.tabs.reload(tab.id);
      await waitLoaded(tab.id, 20000);
      await sleep(1000);
    }
  } else {
    tab = await chrome.tabs.create({ url: w.url, active: true });
    await waitLoaded(tab.id, 20000);
    await sleep(1500);
  }
  await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: x => { window.__desktoppetEdit = x; }, args: [w] });
  await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["picker.js"] });
}

chrome.tabs.onUpdated.addListener((tabId, info, tab) => {
  if (info.status === "complete" && tab.url && /^https?:/.test(tab.url)) armLive(tabId);
});

// ───────── 訊息（content.js、picker.js、popup） ─────────

chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg) return false;
  if (msg.type === "report" && sender.tab) {
    const tab = sender.tab;
    const payload = { ...msg.payload, tab: tab.id };
    const key = keyOf(payload, tab.id);
    (async () => {
      await remember(key, tab.id, tab.windowId);
      payload.place = await placeOf(tab);
      const r = await call("POST", "/v1/web", payload).catch(() => null);
      await chrome.storage.session.set({ connected: !!r, lastReport: Date.now() });
      if (r && r.focus) await focus(key);
      reply({ ok: !!r });
    })();
    poll();
    return true;
  }
  if (msg.type === "watch-live" && sender.tab && msg.id) {
    gotValue(String(msg.id), String(msg.text ?? ""), { live: true, settle: !!msg.settle, tab: sender.tab })
      .then(() => reply({ ok: true }), () => reply({ ok: false }));
    return true;
  }
  if (msg.type === "pets") {
    call("GET", "/v1/pets").then(r => reply({ ok: !!r, pets: (r && r.pets) || [] }), () => reply({ ok: false, pets: [] }));
    return true;
  }
  if (msg.type === "watch-add" && msg.watch) {
    (async () => {
      const id = await serial(async () => {
        const list = await getWatches();
        const edit = msg.watch.id ? list.find(x => x.id === msg.watch.id) : null;
        const w = makeWatch(msg.watch, edit);
        if (edit) list[list.indexOf(edit)] = w;
        else list.push(w);
        await saveWatches(list);
        return w.id;
      });
      if (sender.tab) await armLive(sender.tab.id, true);
      reply({ ok: true, id });
    })();
    return true;
  }
  if (msg.type === "watch-remove") {
    (async () => {
      const gone = (await getWatches()).find(x => x.id === msg.id);
      await serial(async () => saveWatches((await getWatches()).filter(x => x.id !== msg.id)));
      if (gone) for (const t of await tabsOf(gone.url)) await armLive(t.id, true);
      await watchReport({ watch: msg.id, ended: true });
      reply({ ok: true });
    })();
    return true;
  }
  if (msg.type === "watch-edit") {
    editWatch(msg.id).catch(() => {});
    reply({ ok: true }); // 先回覆：切分頁時 popup 會關掉
    return false;
  }
  if (msg.type === "watch-pause") {
    pauseWatch(String(msg.id), !!msg.paused).then(() => reply({ ok: true }), () => reply({ ok: false }));
    return true;
  }
  if (msg.type === "watch-check") {
    checkWatch(msg.id).then(text => reply({ ok: true, text }));
    return true;
  }
  return false;
});

// 保險：每 30 秒醒來看看有沒有要切換的分頁；每分鐘看看哪個盯哨到時間了、即時盯哨的觀察者還在不在
chrome.alarms.create("desktoppet-poll", { periodInMinutes: 0.5 });
chrome.alarms.create("desktoppet-watch", { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener(a => {
  if (a.name === "desktoppet-poll") poll();
  if (a.name === "desktoppet-watch") checkDue();
});
chrome.runtime.onStartup.addListener(() => armLive());
chrome.runtime.onInstalled.addListener(() => armLive());

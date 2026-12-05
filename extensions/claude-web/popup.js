"use strict";
const $ = id => document.getElementById(id);

async function check() {
  const { port = 47213 } = await chrome.storage.local.get("port");
  $("port").value = port;
  try {
    const r = await fetch(`http://127.0.0.1:${port}/v1/ping`).then(x => x.json());
    $("status").innerHTML = r && r.app === "DesktopPet"
      ? '<span class="ok">✔ 已連上 DesktopPet</span>'
      : '<span class="bad">連到的不是 DesktopPet</span>';
  } catch (e) {
    $("status").innerHTML = '<span class="bad">連不上：DesktopPet 有在執行嗎？</span><br>（系統匣 →「工作」→「接收工作回報」要打勾）';
  }
}

function condText(c) {
  switch (c?.type) {
    case "up": return "數字變大時叫你";
    case "down": return "數字變小時叫你";
    case "below": return `低於 ${c.value} 時叫你`;
    case "above": return `高於 ${c.value} 時叫你`;
    case "contains": return `出現「${c.value}」時叫你`;
    default: return "變了就叫你";
  }
}

function ago(t) {
  if (!t) return "還沒看過";
  const s = Math.round((Date.now() - t) / 1000);
  return s < 60 ? "剛剛" : s < 3600 ? `${Math.floor(s / 60)} 分鐘前` : `${Math.floor(s / 3600)} 小時前`;
}

async function listWatches() {
  const { watches = [] } = await chrome.storage.local.get("watches");
  const ul = $("watches");
  ul.textContent = "";
  for (const w of watches) {
    const li = document.createElement("li");
    const b = document.createElement("b");
    b.textContent = w.name;
    b.title = w.url;
    const v = document.createElement("div");
    v.className = "v";
    v.textContent = w.last ?? "（還沒讀到）";
    v.title = w.last ?? "";
    const meta = document.createElement("div");
    meta.className = "small";
    const how = w.live
      ? (w.away ? "即時（分頁沒開，暫停中）" : "即時")
      : `每 ${w.intervalMin} 分鐘${w.reload ? "，先重新整理" : ""}`
        + (w.background === false ? (w.away ? "（分頁沒開，暫停中）" : "，分頁關掉時暫停") : "");
    meta.textContent = (w.paused ? "已暫停・" : "") + `${how}・${condText(w.cond)}・${ago(w.lastCheck)}看過`
      + (w.petName ? `・交給${w.petName}` : "") + (w.quiet ? "・安靜" : "")
      + (w.fails ? `・找不到 ${w.fails} 次` : "");
    if (w.paused) li.classList.add("paused");
    const act = document.createElement("div");
    act.className = "act";
    const now = document.createElement("button");
    now.textContent = "現在看一次";
    now.onclick = async () => {
      now.disabled = true;
      now.textContent = "看中…";
      await chrome.runtime.sendMessage({ type: "watch-check", id: w.id });
      listWatches();
    };
    const pause = document.createElement("button");
    pause.textContent = w.paused ? "繼續" : "暫停";
    pause.title = w.paused ? "繼續盯（暫停期間的變化不會叫你）" : "先不要盯，設定都留著";
    pause.onclick = async () => {
      pause.disabled = true;
      await chrome.runtime.sendMessage({ type: "watch-pause", id: w.id, paused: !w.paused });
      listWatches();
    };
    const edit = document.createElement("button");
    edit.textContent = "改設定…";
    edit.onclick = () => editWatch(w);
    const del = document.createElement("button");
    del.textContent = "不盯了";
    del.onclick = async () => {
      await chrome.runtime.sendMessage({ type: "watch-remove", id: w.id });
      listWatches();
    };
    if (w.paused) act.append(pause, edit, del);
    else act.append(now, pause, edit, del);
    li.append(b, v, meta, act);
    ul.append(li);
  }
}

// 改設定：切到（或打開）盯著的網頁，放進選取工具並填好原本的設定。
// 切分頁時這個小視窗會關掉，所以交給背景去做；網站的權限要在這裡（你按了按鈕）先確認。
async function editWatch(w) {
  let origin;
  try { origin = new URL(w.url).origin; } catch (e) { return; }
  const granted = await chrome.permissions.request({ origins: [origin + "/*"] }).catch(() => false);
  if (!granted) {
    $("pickMsg").innerHTML = '<span class="bad">要允許讀取這個網站，才能改設定。</span>';
    return;
  }
  await chrome.runtime.sendMessage({ type: "watch-edit", id: w.id }).catch(() => {});
  window.close();
}

// 盯這個頁面：先取得這個網站的權限（之後才能在背景重新整理、讀取），再把選取工具放進頁面
$("pick").addEventListener("click", async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  let origin;
  try { origin = new URL(tab.url).origin; } catch (e) { origin = null; }
  if (!tab || !origin || !/^https?:/.test(origin)) {
    $("pickMsg").innerHTML = '<span class="bad">這個頁面不能盯（只能盯一般的網頁）。</span>';
    return;
  }
  const granted = await chrome.permissions.request({ origins: [origin + "/*"] }).catch(() => false);
  if (!granted) {
    $("pickMsg").innerHTML = '<span class="bad">要允許讀取這個網站，才能在背景幫你看。</span>';
    return;
  }
  try {
    await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["picker.js"] });
    window.close();
  } catch (e) {
    $("pickMsg").innerHTML = '<span class="bad">沒辦法在這個頁面上選：' + String(e.message || e).replace(/</g, "&lt;") + "</span>";
  }
});

$("downloads").addEventListener("change", () => chrome.storage.local.set({ downloads: $("downloads").checked }));
chrome.storage.local.get("downloads").then(({ downloads }) => { $("downloads").checked = downloads !== false; });

$("save").addEventListener("click", async () => {
  const p = Number($("port").value);
  if (p > 0 && p < 65536) await chrome.storage.local.set({ port: p });
  check();
});

check();
listWatches();

// DesktopPet：在 claude.ai 頁面上判斷這個對話的狀態，交給背景程式（background.js）轉給本機的 DesktopPet。
// 只讀頁面上看得到的狀態：有沒有在回覆、有沒有等你按「允許」、對話標題、最後一則回覆的開頭。
// 不讀你輸入的內容、不送到網路上的任何地方。
//
// claude.ai 的頁面隨時可能改版：判斷方式都集中在 detect()，找不到時就當作「沒事」。
(() => {
  "use strict";

  const HEARTBEAT_MS = 5000;
  let last = null;          // 上次送出的內容（JSON 字串）
  let lastKey = null;       // 上次的對話（換對話時告訴寵物上一個結束了）
  let wasBusy = false;      // 剛剛還在回覆
  let doneUnseen = false;   // 回覆完了、你還沒回來看

  function conversationId() {
    const m = location.pathname.match(/\/chat\/([0-9a-f-]{8,})/i);
    return m ? m[1] : null;
  }

  function title() {
    return (document.title || "").replace(/\s*[-–|]\s*Claude\s*$/i, "").trim() || "claude.ai";
  }

  function visible(el) {
    if (!el) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  }

  // 正在回覆：有「停止」按鈕，或訊息標記著 streaming
  function busy() {
    if (document.querySelector('[data-is-streaming="true"]')) return true;
    for (const b of document.querySelectorAll("button[aria-label]")) {
      const label = b.getAttribute("aria-label") || "";
      if (/^stop/i.test(label) && visible(b)) return true;
    }
    return false;
  }

  // 等你決定：工具使用的「允許」按鈕
  function needsYou() {
    for (const b of document.querySelectorAll("button")) {
      const t = (b.textContent || "").trim();
      if (/^(allow once|always allow|allow for this chat|允許一次|一律允許|允許)$/i.test(t) && visible(b)) return true;
    }
    return false;
  }

  // 最後一則回覆的文字（給小卡用）
  function lastReply() {
    const sel = ['[data-is-streaming]', '.font-claude-message', '[data-testid="assistant-message"]'];
    for (const s of sel) {
      const all = document.querySelectorAll(s);
      if (all.length) {
        const text = (all[all.length - 1].innerText || "").trim();
        if (text) return text;
      }
    }
    return "";
  }

  function firstLine(text, max) {
    const line = (text.split(/\r?\n/).find(l => l.trim()) || "").trim();
    return line.length > max ? line.slice(0, max) + "…" : line;
  }

  function seenNow() {
    return document.visibilityState === "visible" && document.hasFocus();
  }

  function detect() {
    const isBusy = busy();
    const asking = !isBusy && needsYou();
    if (wasBusy && !isBusy && !asking) doneUnseen = !seenNow();
    if (isBusy || asking) doneUnseen = false;
    if (doneUnseen && seenNow()) doneUnseen = false; // 你回來看了
    wasBusy = isBusy;

    const reply = lastReply();
    let state = "idle", text = "";
    if (asking) { state = "needs-you"; text = "等你決定要不要允許"; }
    else if (isBusy) { state = "working"; text = firstLine(reply, 50) || "回覆中…"; }
    else if (doneUnseen) { state = "done"; text = firstLine(reply, 50) || "回覆好了"; }
    return {
      conversation: conversationId(),
      title: title(),
      state,
      text,
      detail: reply.length > 3000 ? reply.slice(0, 3000) + "…" : reply,
    };
  }

  function send(payload) {
    try {
      chrome.runtime.sendMessage({ type: "report", payload }, () => void chrome.runtime.lastError);
    } catch (e) {
      // 擴充功能重新載入後，舊的頁面會失去連線：不用處理
    }
  }

  function report(force) {
    const p = detect();
    const key = p.conversation || "";
    if (lastKey !== null && lastKey !== key) {
      send({ conversation: lastKey || null, ended: true }); // 換到別的對話（新對話還沒有 id 時用分頁代表）
    }
    lastKey = key;
    const json = JSON.stringify(p);
    if (!force && json === last) return;
    last = json;
    send(p);
  }

  let pending = null;
  const observer = new MutationObserver(() => {
    if (pending) return;
    pending = setTimeout(() => { pending = null; report(false); }, 400);
  });
  observer.observe(document.documentElement, { subtree: true, childList: true, attributes: true, attributeFilter: ["data-is-streaming", "aria-label", "disabled"] });

  document.addEventListener("visibilitychange", () => report(false));
  window.addEventListener("focus", () => report(false));
  window.addEventListener("pagehide", () => {
    send({ conversation: lastKey || null, ended: true });
  });
  setInterval(() => report(true), HEARTBEAT_MS); // 心跳：DesktopPet 才知道分頁還開著
  report(true);
})();

// DesktopPet 控制面板。
// 只負責顯示 App 送來的狀態、把「按了哪個按鈕」交給 App（chrome.webview.postMessage）；要做什麼由 App 決定。
// 工作的標題、文字、回覆都可能來自外面（網頁、Claude 的回覆）：一律用 textContent，不當成 HTML。
(() => {
  "use strict";

  const host = window.chrome && window.chrome.webview;
  const $ = id => document.getElementById(id);

  function send(cmd, key, arg) {
    const msg = { cmd };
    if (key != null) msg.key = key;
    if (arg != null) msg.arg = arg;
    if (host) host.postMessage(JSON.stringify(msg));
  }

  function el(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  function setText(e, text) {
    if (e.textContent !== text) e.textContent = text;
  }

  let state = null;
  let openKey = null; // 展開的工作

  // ───────── 分頁 ─────────

  let tab = "home";
  function showTab(name) {
    for (const b of document.querySelectorAll("#tabs button")) b.classList.toggle("on", b.dataset.tab === name);
    for (const p of document.querySelectorAll(".page")) p.classList.toggle("on", p.id === name);
    // 記憶體分頁開著時 App 才掃描每個程式
    if ((name === "memory") !== (tab === "memory")) send("memory", null, name === "memory" ? "on" : "off");
    tab = name;
  }
  for (const b of document.querySelectorAll("#tabs button")) b.addEventListener("click", () => showTab(b.dataset.tab));

  // ───────── 按鈕 ─────────

  for (const b of document.querySelectorAll("[data-cmd]")) b.addEventListener("click", () => send(b.dataset.cmd));
  for (const b of document.querySelectorAll("#awake-mode button")) b.addEventListener("click", () => send("keepAwake", null, b.dataset.mode));
  for (const b of document.querySelectorAll("[data-for]")) b.addEventListener("click", () => send("keepAwakeFor", null, b.dataset.for));
  $("all-jobs").addEventListener("click", () => showTab("jobs"));
  $("mem-more").addEventListener("click", () => showTab("memory"));
  $("mem-open").addEventListener("click", () => send("processes"));
  for (const b of document.querySelectorAll("#mem-alert button")) b.addEventListener("click", () => send("memAlert", null, b.dataset.alert));
  $("close").addEventListener("click", () => send("close"));
  $("pin").addEventListener("click", () => send("pin", null, document.body.classList.contains("pinned") ? "off" : "on"));

  // 釘住時拖標題列移動面板（按鈕除外）
  $("head").addEventListener("mousedown", e => {
    if (e.button !== 0 || !document.body.classList.contains("pinned") || e.target.closest("button")) return;
    e.preventDefault();
    send("drag");
  });

  document.addEventListener("keydown", e => {
    if (e.key === "Escape") send("close");
  });
  // 不要瀏覽器的右鍵選單（選取的文字照樣可以 Ctrl+C）
  document.addEventListener("contextmenu", e => {
    if (!e.target.closest("pre")) e.preventDefault();
  });

  // ───────── 工作 ─────────

  function petImage(job, cls) {
    if (job.petImage) {
      const img = el("img", cls);
      img.alt = "";
      img.src = job.petImage;
      return img;
    }
    return el("div", cls + " none");
  }

  function toggleJob(key) {
    if (openKey === key) {
      openKey = null;
      send("fold");
    } else {
      openKey = key;
      send("open", key);
    }
    render();
  }

  const jobViews = new Map(); // key → 畫面上的元素（更新時重複使用，捲動位置才不會跳掉）

  function jobView(job) {
    let v = jobViews.get(job.key);
    if (!v) {
      v = {};
      v.root = el("div", "job");
      v.head = el("div", "job-head");
      v.petBox = el("div");
      v.main = el("div", "job-main");
      v.titleRow = el("div", "job-title");
      v.dot = el("span", "dot");
      v.title = el("span", "t");
      v.titleRow.append(v.dot, v.title);
      v.text = el("div", "job-text");
      v.progress = el("div", "progress");
      v.bar = el("div");
      v.progress.append(v.bar);
      v.main.append(v.titleRow, v.text, v.progress);
      v.meta = el("div", "job-meta");
      v.head.append(v.petBox, v.main, v.meta);
      v.body = el("div", "job-body");
      v.sub = el("div", "job-sub");
      v.detail = el("pre");
      v.history = el("pre", "history");
      v.actions = el("div", "job-actions");
      v.body.append(v.sub, v.detail, v.history, v.actions);
      v.root.append(v.head, v.body);
      v.head.addEventListener("click", () => toggleJob(v.key));
      v.key = job.key;
      v.petSrc = undefined;
      v.actionsKey = "";
      jobViews.set(job.key, v);
    }
    v.root.className = `job s-${job.state}${job.pending ? " pending" : ""}${job.seen ? " seen" : ""}${job.dismissed ? " dismissed" : ""}${openKey === job.key ? " open" : ""}`;
    if (v.petSrc !== (job.petImage || null)) {
      v.petSrc = job.petImage || null;
      v.petBox.replaceChildren(petImage(job, "pet"));
    }
    setText(v.title, job.title);
    setText(v.text, job.text || job.stateName);
    v.progress.hidden = job.progress == null;
    if (job.progress != null) v.bar.style.width = `${Math.round(job.progress * 100)}%`;
    setText(v.meta, job.since);
    setText(v.sub, `${job.kind}・${job.stateName}（${job.since}）${job.seen ? "・看過了" : ""}${job.pet ? `・${job.pet}負責` : job.dismissed ? "・你先放下了（有新消息會再叫你）" : "・還沒有寵物負責"}`);
    v.detail.hidden = !job.detail;
    setText(v.detail, job.detail);
    setText(v.history, "── 紀錄 ──\n" + job.history.map(h => `${h.time}  ${h.state}  ${h.text}`).join("\n"));
    const actionsKey = job.actions.join("|");
    if (actionsKey !== v.actionsKey) {
      v.actionsKey = actionsKey;
      v.actions.replaceChildren(...job.actions.map((label, i) => {
        const b = el("button", (label === "拿掉這份工作" || label === "停止並拿掉" || label === "從清單拿掉") ? "danger" : i === 0 ? "primary" : "", label);
        b.addEventListener("click", e => {
          e.stopPropagation();
          send("jobAction", v.key, label);
        });
        return b;
      }));
    }
    return v.root;
  }

  function renderJobs(jobs) {
    const list = $("job-list");
    const keys = new Set(jobs.map(j => j.key));
    for (const k of [...jobViews.keys()]) if (!keys.has(k)) jobViews.delete(k);
    if (openKey && !keys.has(openKey)) openKey = null;
    const nodes = jobs.map(jobView);
    // 順序一樣就不動 DOM（展開的內容、捲動位置不會跳）
    const same = nodes.length === list.children.length && nodes.every((n, i) => list.children[i] === n);
    if (!same) list.replaceChildren(...nodes);
    $("no-jobs").hidden = jobs.length > 0;
  }

  function renderWaiting(jobs) {
    const box = $("waiting");
    const waiting = jobs.filter(j => j.pending);
    if (waiting.length === 0) {
      box.replaceChildren(el("div", "none", jobs.length ? `沒有等你看的（${jobs.length} 份工作進行中或看過了）` : "沒有等你看的"));
      return;
    }
    box.replaceChildren(...waiting.slice(0, 4).map(j => {
      const row = el("div", `waiting-item s-${j.state}`);
      const main = el("div", "w-main");
      const title = el("div", "w-title");
      const dot = el("span", "dot");
      dot.style.display = "inline-block";
      dot.style.marginRight = "6px";
      title.append(dot, document.createTextNode(j.title));
      main.append(title, el("div", "w-text", j.text || j.stateName));
      row.append(petImage(j, "pet"), main);
      row.addEventListener("click", () => {
        showTab("jobs");
        if (openKey !== j.key) toggleJob(j.key);
      });
      return row;
    }).concat(waiting.length > 4 ? [el("div", "none", `還有 ${waiting.length - 4} 份…`)] : []));
  }


  // ───────── 記憶體 ─────────
  // 只顯示：總量、提醒、用最多的程式。點一個程式 = 打開「程式與連接埠」視窗並搜尋它（結束程式只在那個視窗裡）。

  function meter(bar, status) {
    bar.style.width = `${Math.max(0, Math.min(100, status.percent))}%`;
    bar.className = status.level === "ok" ? "" : status.level;
  }

  function renderMemory() {
    const m = (state && state.memory) || {};
    const st = m.status;
    $("mem-home").hidden = !st;
    if (st) {
      meter($("mem-home-bar"), st);
      meter($("mem-bar"), st);
      setText($("mem-home-text"), `${st.text}・${st.sub}`);
      setText($("mem-text"), st.text);
      setText($("mem-sub"), st.sub);
    }
    for (const b of document.querySelectorAll("#mem-alert button")) b.classList.toggle("on", b.dataset.alert === m.alert);
    const groups = m.groups || [];
    $("mem-loading").hidden = !!m.scanned;
    const sig = JSON.stringify(groups);
    const list = $("mem-list");
    if (list.dataset.sig === sig) return;
    list.dataset.sig = sig;
    list.replaceChildren(...groups.map(g => {
      const row = el("div", "app-head app");
      row.title = `在「程式與連接埠」裡找 ${g.search}`;
      const main = el("div", "app-main");
      main.append(el("span", "app-title", g.title), el("span", "app-count", g.count > 1 ? `${g.count} 個` : ""));
      row.append(main, el("span", "app-size", g.size));
      row.addEventListener("click", () => send("processes", null, g.search));
      return row;
    }));
  }

  // ───────── 全部 ─────────

  function render() {
    const s = state;
    if (!s) return;
    document.body.classList.toggle("pinned", !!s.pinned);
    setText($("sub"), s.sub || "");

    const visible = !s.hidden;
    $("t-visible").classList.toggle("on", visible);
    setText($("s-visible"), visible ? "顯示中・按一下藏起來" : "藏起來了・按一下顯示");
    $("t-focus").classList.toggle("on", !!s.focus);
    setText($("s-focus"), s.focus ? "開著：寵物睡覺、不擋滑鼠" : "關著");

    const a = s.awake || {};
    setText($("awake-status"), a.status || "");
    $("awake-warn").hidden = !a.ignored;
    setText($("awake-warn"), a.ignored ? "⚠ " + a.ignored : "");
    for (const b of document.querySelectorAll("#awake-mode button")) b.classList.toggle("on", b.dataset.mode === a.mode);
    $("awake-cancel").hidden = !a.until;
    if (a.until) setText($("awake-cancel"), `取消暫時（到 ${a.until}）`);

    const jobs = s.jobs || [];
    const pending = jobs.filter(j => j.pending).length;
    $("badge").hidden = pending === 0;
    setText($("badge"), String(pending));
    renderWaiting(jobs);
    renderJobs(jobs);
    renderMemory();
  }

  if (host) {
    host.addEventListener("message", e => {
      const m = e.data;
      if (!m || typeof m !== "object") return;
      if (m.type === "state") {
        state = m;
        render();
      } else if (m.type === "show") {
        // 面板打開：有等你看的就直接到工作分頁並展開第一個
        if (m.tab) showTab(m.tab);
        if (m.open && openKey !== m.open) {
          openKey = m.open;
          render();
        }
      }
    });
  }
  // 給沒有 App 的時候預覽用（瀏覽器直接開 index.html）
  window.__panel = { setState: s => { state = s; render(); }, showTab };
  send("ready");
})();

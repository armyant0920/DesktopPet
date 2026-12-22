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
    if (e.key === "Escape" && !e.defaultPrevented) send("close");
  });
  // 不要瀏覽器的右鍵選單（選取的文字照樣可以 Ctrl+C）
  document.addEventListener("contextmenu", e => {
    if (!e.target.closest("pre, textarea, input")) e.preventDefault();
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


  // ───────── 便利貼 ─────────
  // 文字是你自己打的，但一樣用 textContent 顯示。時間怎麼抓、什麼時候叫都在 App（Core 的 Features/Notes）。

  // 和 Core 的 NoteColors 一樣
  const NOTE_COLORS = [
    { name: "yellow", label: "黃", back: "#FFF3A8" },
    { name: "pink", label: "粉紅", back: "#FFD3E0" },
    { name: "green", label: "綠", back: "#CDEFC4" },
    { name: "blue", label: "藍", back: "#CFE4FF" },
    { name: "purple", label: "紫", back: "#E3D6FF" },
  ];
  const REPEATS = [["none", "不重複"], ["daily", "每天"], ["weekdays", "平日（一到五）"], ["weekly", "每週"], ["monthly", "每月"]];

  const noteViews = new Map();
  let editingNote = null; // 正在改文字的便利貼
  let dueNote = null;     // 打開提醒時間的便利貼
  let doneOpen = false;
  let highlightNote = null;

  function localIso(d) {
    const p = n => String(n).padStart(2, "0");
    return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
  }
  function tomorrowNine() {
    const d = new Date();
    d.setDate(d.getDate() + 1);
    d.setHours(9, 0, 0, 0);
    return localIso(d);
  }

  function toolButton(text, title, onClick) {
    const b = el("button", "n-tool", text);
    if (title) b.title = title;
    b.addEventListener("click", e => {
      e.stopPropagation();
      onClick();
    });
    return b;
  }

  function startEdit(v) {
    if (editingNote === v.id || v.data.done) return;
    editingNote = v.id;
    const area = el("textarea", "n-edit");
    area.value = v.data.text;
    area.maxLength = 4000;
    area.rows = Math.min(8, Math.max(2, v.data.text.split("\n").length + 1));
    let cancelled = false;
    area.addEventListener("keydown", e => {
      if (e.key === "Escape") {
        e.preventDefault();
        cancelled = true;
        area.blur();
      } else if (e.key === "Enter" && e.ctrlKey) {
        e.preventDefault();
        area.blur();
      }
    });
    area.addEventListener("blur", () => {
      if (!cancelled && area.value !== v.data.text) send("noteText", v.id, area.value);
      editingNote = null;
      area.replaceWith(v.text);
      render();
    });
    v.text.replaceWith(area);
    area.focus();
  }

  function toggleDue(v) {
    dueNote = dueNote === v.id ? null : v.id;
    if (dueNote) {
      v.dueInput.value = v.data.due || tomorrowNine();
      v.repeatSel.value = v.data.repeatKind || "none";
    }
    render();
  }

  function noteView(n) {
    let v = noteViews.get(n.id);
    if (!v) {
      v = { id: n.id };
      v.root = el("div", "note");
      v.row = el("div", "n-row");
      v.check = el("input");
      v.check.type = "checkbox";
      v.check.title = "完成";
      v.check.addEventListener("change", () => send("noteDone", v.id, v.check.checked ? "on" : "off"));
      v.rep = el("span", "n-rep", "↻");
      v.rep.title = "重複的提醒：到了就叫，不用打勾";
      v.main = el("div", "n-main");
      v.text = el("div", "n-text");
      v.text.title = "點一下修改（Ctrl+Enter 或點外面存檔，Esc 取消）";
      v.text.addEventListener("click", () => startEdit(v));
      v.when = el("div", "n-when");
      v.main.append(v.text, v.when);
      v.row.append(v.check, v.rep, v.main);

      v.tools = el("div", "n-tools");
      v.bDue = toolButton("提醒", "設定提醒時間、重複", () => toggleDue(v));
      v.bStick = toolButton("貼到桌面", "", () => send("noteStick", v.id, v.data.stuck ? "off" : "on"));
      v.swatches = el("span", "swatches");
      for (const c of NOTE_COLORS) {
        const s = el("button", "sw");
        s.style.background = c.back;
        s.title = c.label;
        s.addEventListener("click", e => {
          e.stopPropagation();
          send("noteColor", v.id, c.name);
        });
        v.swatches.append(s);
      }
      v.bDel = toolButton("刪除", "刪除這張（可以復原）", () => send("noteDelete", v.id));
      v.bDel.classList.add("danger");
      v.tools.append(v.bDue, v.bStick, v.swatches, v.bDel);

      v.editor = el("div", "n-due");
      v.dueInput = el("input");
      v.dueInput.type = "datetime-local";
      v.repeatSel = el("select");
      for (const [value, label] of REPEATS) {
        const o = el("option", null, label);
        o.value = value;
        v.repeatSel.append(o);
      }
      const save = toolButton("確定", null, () => {
        if (!v.dueInput.value) return;
        send("noteDue", v.id, `${v.dueInput.value}|${v.repeatSel.value}`);
        dueNote = null;
        render();
      });
      save.classList.add("primary");
      v.bClear = toolButton("拿掉提醒", null, () => {
        send("noteDue", v.id, "");
        dueNote = null;
        render();
      });
      const cancel = toolButton("取消", null, () => {
        dueNote = null;
        render();
      });
      v.editor.append(v.dueInput, v.repeatSel, save, v.bClear, cancel);
      v.root.append(v.row, v.tools, v.editor);
      noteViews.set(n.id, v);
    }
    v.data = n;
    v.root.className = `note${n.done ? " done" : ""}${n.overdue ? " overdue" : ""}${n.calling ? " calling" : ""}${highlightNote === n.id ? " highlight" : ""}${dueNote === n.id ? " editing" : ""}`;
    v.root.style.setProperty("--note", n.back);
    v.check.hidden = n.repeat && !n.done;
    v.check.checked = n.done;
    v.rep.hidden = !(n.repeat && !n.done);
    if (editingNote !== n.id) setText(v.text, n.text || "（空白）");
    v.when.hidden = !n.when;
    setText(v.when, n.when ? `${n.repeat ? "↻" : "⏰"} ${n.when}${n.calling ? "・正在叫你" : ""}${n.pet ? `・${n.pet}提醒` : ""}` : "");
    setText(v.bDue, n.when ? "改提醒" : "提醒");
    setText(v.bStick, n.stuck ? "從桌面收回" : "貼到桌面");
    v.bStick.title = n.stuck ? "收回來：只留在這裡，不貼在桌面" : "貼在桌面上（和寵物一樣在其他視窗後面，點它才到前面）";
    v.bClear.hidden = !n.due;
    v.tools.hidden = n.done;
    return v.root;
  }

  function syncChildren(box, nodes) {
    const same = nodes.length === box.children.length && nodes.every((n, i) => box.children[i] === n);
    if (!same) box.replaceChildren(...nodes);
  }

  function renderNotes() {
    const ns = (state && state.notes) || { list: [], doneCount: 0 };
    const list = ns.list || [];
    const ids = new Set(list.map(n => n.id));
    for (const k of [...noteViews.keys()]) if (!ids.has(k)) noteViews.delete(k);
    if (dueNote && !ids.has(dueNote)) dueNote = null;
    const open = list.filter(n => !n.done), done = list.filter(n => n.done);
    const openNodes = open.map(noteView), doneNodes = done.map(noteView);
    // 正在打字、選時間的時候不要重排（焦點會不見）
    if (!editingNote && !dueNote) {
      syncChildren($("note-list"), openNodes);
      syncChildren($("note-done-list"), doneOpen ? doneNodes : []);
    }
    $("no-notes").hidden = list.length > 0;
    $("done-head").hidden = !ns.doneCount;
    setText($("done-toggle"), `${doneOpen ? "▾" : "▸"} 已完成（${ns.doneCount || 0}）`);
    $("note-done-list").hidden = !doneOpen;
    $("note-undo").hidden = !ns.undo;
    if (ns.undo) setText($("note-undo-text"), `刪除了「${ns.undo}」`);

    const calling = open.filter(n => n.calling).length;
    $("note-badge").hidden = calling === 0;
    setText($("note-badge"), String(calling));

    // 首頁：接下來的三張
    const next = open.slice(0, 3);
    const box = $("notes-next");
    const sig = JSON.stringify(next.map(n => [n.id, n.text, n.when, n.overdue, n.calling]));
    if (box.dataset.sig !== sig) {
      box.dataset.sig = sig;
      box.replaceChildren(...(next.length ? next.map(n => {
        const row = el("div", `note-mini${n.overdue || n.calling ? " overdue" : ""}`);
        row.style.setProperty("--note", n.back);
        const line = (n.text || "").split("\n").find(l => l.trim()) || "（空白）";
        row.append(el("span", "nm-text", line), el("span", "nm-when", n.when || ""));
        row.addEventListener("click", () => showNote(n.id));
        return row;
      }) : [el("div", "none", "沒有便利貼。右鍵點寵物 →「記一下…」，或按右上角。")]));
    }
  }

  function showNote(id) {
    showTab("notes");
    highlightNote = id;
    render();
    const v = id && noteViews.get(id);
    if (v) v.root.scrollIntoView({ block: "nearest" });
    setTimeout(() => {
      if (highlightNote === id) {
        highlightNote = null;
        render();
      }
    }, 2500);
  }

  const noteNew = $("note-new");
  let previewTimer = 0;
  function addNote() {
    const text = noteNew.value.trim();
    if (!text) return;
    send("noteAdd", $("note-stick").checked ? "stick" : null, text);
    noteNew.value = "";
    setText($("note-preview"), "");
    $("note-add").disabled = true;
  }
  noteNew.addEventListener("input", () => {
    $("note-add").disabled = !noteNew.value.trim();
    clearTimeout(previewTimer);
    previewTimer = setTimeout(() => send("notePreview", null, noteNew.value.slice(0, 4000)), 250);
  });
  noteNew.addEventListener("keydown", e => {
    if (e.key === "Enter" && e.ctrlKey) {
      e.preventDefault();
      addNote();
    } else if (e.key === "Escape" && noteNew.value) {
      e.preventDefault();
      noteNew.value = "";
      setText($("note-preview"), "");
      $("note-add").disabled = true;
    }
  });
  $("note-add").addEventListener("click", addNote);
  $("note-undo-btn").addEventListener("click", () => send("noteUndo"));
  $("done-toggle").addEventListener("click", () => {
    doneOpen = !doneOpen;
    render();
  });
  $("notes-more").addEventListener("click", () => {
    showTab("notes");
    noteNew.focus();
  });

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
    renderNotes();
  }

  if (host) {
    host.addEventListener("message", e => {
      const m = e.data;
      if (!m || typeof m !== "object") return;
      if (m.type === "state") {
        state = m;
        render();
      } else if (m.type === "notePreview") {
        setText($("note-preview"), m.text || (noteNew.value.trim() ? "沒有提醒，只記下來" : ""));
      } else if (m.type === "show") {
        // 面板打開：有等你看的就直接到工作分頁並展開第一個；便利貼 = 到便利貼分頁（捲到那一張）
        if (m.tab) showTab(m.tab);
        if (m.tab === "notes") {
          if (m.note) showNote(m.note);
          else noteNew.focus();
        }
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

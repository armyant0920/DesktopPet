// DesktopPet：在網頁上點選要盯的東西（由擴充功能的按鈕放進目前的分頁；只在你按了之後執行一次）。
// 滑鼠移過去會框起來，點一下選定，然後設定怎麼看（即時／定時）、什麼時候叫你、交給哪隻寵物。Esc 取消。
// 改設定時，擴充功能先把原本的設定放在 window.__desktoppetEdit，再放進這個檔案。
(() => {
  "use strict";
  if (window.__desktoppetPicker) window.__desktoppetPicker.stop();
  const editing = window.__desktoppetEdit || null;
  delete window.__desktoppetEdit;

  const host = document.createElement("div");
  host.id = "desktoppet-picker";
  host.style.cssText = "all: initial; color-scheme: light only; position: fixed; inset: 0; z-index: 2147483647; pointer-events: none;";
  const root = host.attachShadow({ mode: "open" });
  root.innerHTML = `
<style>
  /* 網頁或瀏覽器的深色主題不能影響面板：輸入框、選單、按鈕都固定用淺色、文字顏色寫死 */
  :host { color-scheme: light only; }
  * { box-sizing: border-box; font: 13px/1.5 "Microsoft JhengHei UI", "Segoe UI", sans-serif; }
  .panel, .panel * { color-scheme: light only; }
  input, select, button, option { color: #3a3226; -webkit-text-fill-color: #3a3226; background-color: #fff; forced-color-adjust: none; opacity: 1; }
  input[type=checkbox], input[type=radio] { accent-color: #f08014; width: 14px; height: 14px; vertical-align: -2px; margin: 0 4px 0 0; }
  .box { position: fixed; border: 2px solid #f08014; background: rgba(240,128,20,.12); border-radius: 3px; pointer-events: none; display: none; }
  .bar { position: fixed; top: 8px; left: 50%; transform: translateX(-50%); background: #3a3226; color: #fffdf6; padding: 6px 14px;
         border-radius: 16px; box-shadow: 0 2px 10px rgba(0,0,0,.3); pointer-events: auto; }
  .bar button { margin-left: 8px; }
  .panel { position: fixed; width: 340px; background: #fffdf6; color: #3a3226; border: 1px solid #c8be9f; border-radius: 8px;
           box-shadow: 0 4px 18px rgba(0,0,0,.25); padding: 12px; pointer-events: auto; display: none;
           max-height: calc(100vh - 16px); overflow: auto; }
  .mode { border: 1px solid #e6dcc0; border-radius: 6px; padding: 2px 8px 6px; margin-top: 6px; background: #fffaf0; }
  .mode label { margin-top: 4px; }
  .mode .small { margin-left: 20px; }
  .sub { margin-left: 20px; }
  input.words { width: 100%; }
  select.pet { max-width: 170px; }
  .panel h1 { font-size: 14px; font-weight: bold; margin: 0 0 6px; }
  .value { background: #fff; border: 1px solid #e0d8c0; border-radius: 4px; padding: 4px 6px; max-height: 64px; overflow: auto;
           word-break: break-all; margin-bottom: 8px; }
  label { display: block; margin-top: 6px; }
  input[type=text], select { border: 1px solid #c8be9f; border-radius: 4px; padding: 2px 4px; background: #fff; }
  input.name { width: 100%; }
  input.val { width: 90px; }
  .row { display: flex; gap: 6px; justify-content: flex-end; margin-top: 10px; }
  button { border: 1px solid #c8be9f; background: #fff; border-radius: 4px; padding: 3px 10px; cursor: pointer; }
  button.go { background: #f08014; border-color: #d06a08; color: #fff; -webkit-text-fill-color: #fff; }
  .small { font-size: 11px; color: #7a6e5a; }
  .ok { color: #2f8a4a; font-weight: bold; }
</style>
<div class="box"></div>
<div class="bar">DesktopPet：點一下要盯的東西（價格、數量、狀態…）<button class="cancel">取消</button></div>
<div class="panel">
  <h1 class="head">盯這個東西</h1>
  <div class="value"></div>
  <label>名稱 <input class="name" type="text" maxlength="60"></label>
  <div class="mode">
    <label><input type="radio" name="mode" value="live" checked> <b>即時</b>：網頁開著時，一變就叫你</label>
    <div class="small">聊天、儀表板這種自己會更新的網頁。分頁要開著（可以放在背景）。</div>
    <label><input type="radio" name="mode" value="timed"> <b>定時</b>：每 <select class="interval">
      <option value="1">1</option><option value="5" selected>5</option><option value="15">15</option>
      <option value="30">30</option><option value="60">60</option><option value="180">180</option>
    </select> 分鐘看一次</label>
    <label class="sub"><input class="reload" type="checkbox" checked> 看之前先重新整理頁面</label>
    <label class="sub"><input class="background" type="checkbox" checked> 分頁關掉時也在背景開一下看</label>
    <div class="small">要重新整理才會更新的網頁（價格、訂單狀態）。不勾第二個的話，分頁關掉時暫停。</div>
  </div>
  <label>什麼時候叫我 <select class="cond">
    <option value="changed">內容變了</option>
    <option value="up">數字變大</option>
    <option value="down">數字變小</option>
    <option value="below">數字低於…</option>
    <option value="above">數字高於…</option>
    <option value="contains">出現文字…</option>
  </select> <input class="val" type="text" style="display:none"></label>
  <label><input class="ignoreTime" type="checkbox" checked> 只有時間、日期變了不算（16:42 → 昨天）</label>
  <label>內容有這些字時不叫 <input class="words" type="text" maxlength="200" placeholder="例如：已讀, 你:（用逗號分開）"></label>
  <label>交給 <select class="pet"><option value="">有空的寵物</option></select></label>
  <label><input class="quiet" type="checkbox"> 安靜：只顯示對話框，寵物不跳起來</label>
  <div class="small petmsg"></div>
  <div class="row">
    <button class="parent" title="選到的範圍太小時，改選包住它的那一層">選大一點</button>
    <button class="again">重新選</button>
    <button class="cancel2">取消</button>
    <button class="go">開始盯</button>
  </div>
  <div class="msg small"></div>
</div>`;
  document.documentElement.appendChild(host);

  const $ = s => root.querySelector(s);
  const box = $(".box"), bar = $(".bar"), panel = $(".panel");
  let picking = true;
  let current = null;
  let repicked = false;

  function textOf(el) {
    return (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim().slice(0, 2000);
  }

  // 選擇器：盡量用認得出來的東西（id、連結網址、title、class），少用「第幾個」。
  // 網頁載入時常常多一個、少一個兄弟元素（例如另一個通知的數字晚一點才畫出來），
  // 只靠「第幾個」的話，位置一跑掉就會讀到旁邊的東西。
  const STATE_CLASS = new Set(["active", "show", "open", "in", "hover", "focus", "focused", "selected", "current",
    "collapse", "collapsed", "collapsing", "disabled", "hidden", "visible", "d-none", "fade"]);
  const unique = s => { try { return document.querySelectorAll(s).length === 1; } catch (e) { return false; } };

  /** 用屬性寫出的選擇器，越前面越好認；class 放在最後（顏色、狀態常常跟著內容變）。 */
  function attrsOf(el) {
    const tag = el.tagName.toLowerCase();
    const attrs = [];
    for (const name of ["href", "title", "aria-label", "name", "data-id", "data-key", "data-target", "data-bs-target"]) {
      const v = el.getAttribute(name);
      // 太長、像流水號或登入憑證的值，下次載入多半不一樣
      if (!v || v.length > 80 || /\d{5,}/.test(v) || /^(javascript:|#$)/i.test(v) || /token|session|sid=|ticket/i.test(v)) continue;
      // 提示文字常常帶著數字（「待辦 (30)」）：數字一變就找不到了
      if ((name === "title" || name === "aria-label") && /\d/.test(v)) continue;
      attrs.push(`${tag}[${name}="${v.replace(/["\\]/g, "\\$&")}"]`);
    }
    const classes = [];
    for (const c of el.classList) {
      if (c.length > 40 || STATE_CLASS.has(c) || /^(ng-|v-|is-|has-|js-)/.test(c) || /\d{3,}/.test(c)) continue;
      classes.push(`${tag}.${CSS.escape(c)}`);
    }
    return { attrs, classes };
  }

  function selectorOf(el) {
    if (el.id && unique("#" + CSS.escape(el.id))) return "#" + CSS.escape(el.id);
    const parts = [];
    let anchored = false;
    let cur = el;
    while (cur && cur.nodeType === 1 && cur !== document.body && cur !== document.documentElement) {
      if (cur.id && unique("#" + CSS.escape(cur.id))) { parts.unshift("#" + CSS.escape(cur.id)); anchored = true; break; }
      const { attrs, classes } = attrsOf(cur);
      // 整份網頁只有一個的屬性（連結網址、title…）：從這裡開始就好。class 不算（之後多出一個同樣 class 的就會認錯）
      const anchor = attrs.find(unique);
      if (anchor) { parts.unshift(anchor); anchored = true; break; }
      let part = cur.tagName.toLowerCase();
      const parent = cur.parentElement;
      if (parent) {
        const same = Array.from(parent.children).filter(c => c.tagName === cur.tagName);
        if (same.length > 1) {
          // 兄弟裡只有它有的屬性或 class；都沒有才用「第幾個」
          const own = attrs.concat(classes).find(sel => same.filter(x => x.matches(sel)).length === 1);
          part = own || `${part}:nth-of-type(${same.indexOf(cur) + 1})`;
        }
      }
      parts.unshift(part);
      cur = parent;
    }
    let sel = parts.join(" > ");
    if (!anchored) sel = "body > " + sel;
    // 保險：寫出來的選擇器一定要指到這個元素，不然改用只看位置的寫法
    try { if (document.querySelector(sel) === el) return sel; } catch (e) { /* 改用下面的 */ }
    return positionOf(el);
  }

  // 只看位置的選擇器（舊的寫法，保險用）
  function positionOf(el) {
    const parts = [];
    let cur = el;
    while (cur && cur.nodeType === 1 && cur !== document.body && cur !== document.documentElement) {
      if (cur.id && unique("#" + CSS.escape(cur.id))) { parts.unshift("#" + CSS.escape(cur.id)); break; }
      let part = cur.tagName.toLowerCase();
      const parent = cur.parentElement;
      if (parent) {
        const same = Array.from(parent.children).filter(c => c.tagName === cur.tagName);
        if (same.length > 1) part += `:nth-of-type(${same.indexOf(cur) + 1})`;
      }
      parts.unshift(part);
      cur = parent;
    }
    let sel = parts.join(" > ");
    if (!sel.startsWith("#")) sel = "body > " + sel;
    return sel;
  }

  function frame(el) {
    const r = el.getBoundingClientRect();
    Object.assign(box.style, { display: "block", left: r.left - 2 + "px", top: r.top - 2 + "px", width: r.width + 4 + "px", height: r.height + 4 + "px" });
  }

  function under(x, y) {
    host.style.display = "none"; // 不要選到自己
    const el = document.elementFromPoint(x, y);
    host.style.display = "";
    return el && el !== document.documentElement && el !== document.body ? el : null;
  }

  function onMove(e) {
    if (!picking) return;
    const el = under(e.clientX, e.clientY);
    if (el) frame(el);
  }

  function onClick(e) {
    if (!picking) return;
    if (e.composedPath().includes(host)) return;
    e.preventDefault();
    e.stopPropagation();
    const el = under(e.clientX, e.clientY);
    if (el) {
      repicked = true;
      choose(el);
    }
  }

  function block(e) {
    if (picking && !e.composedPath().includes(host)) { e.preventDefault(); e.stopPropagation(); }
  }

  function onKey(e) {
    if (e.key === "Escape") stop();
  }

  function choose(el) {
    current = el;
    picking = false;
    bar.style.display = "none";
    frame(el);
    $(".value").textContent = textOf(el) || "（現在是空的）";
    if (!$(".name").value) $(".name").value = (document.title || location.hostname).slice(0, 40);
    const r = el.getBoundingClientRect();
    panel.style.display = "block";
    const w = 320, h = panel.offsetHeight || 330;
    const left = Math.min(Math.max(8, r.left), innerWidth - w - 8);
    const top = r.bottom + 8 + h < innerHeight ? r.bottom + 8 : Math.max(8, r.top - h - 8);
    Object.assign(panel.style, { left: left + "px", top: top + "px" });
    $(".msg").textContent = "";
  }

  function again() {
    repicked = true;
    panel.style.display = "none";
    bar.style.display = "";
    picking = true;
    current = null;
  }

  const mode = () => root.querySelector('input[name="mode"]:checked').value;
  function syncMode() {
    const timed = mode() === "timed";
    $(".interval").disabled = !timed;
    $(".reload").disabled = !timed;
    $(".background").disabled = !timed;
  }
  root.querySelectorAll('input[name="mode"]').forEach(r => r.addEventListener("change", syncMode));
  syncMode();

  // 可以交給哪幾隻寵物（DesktopPet 沒開的話只有「有空的寵物」）
  chrome.runtime.sendMessage({ type: "pets" }).then(r => {
    const sel = $(".pet");
    for (const p of (r && r.pets) || []) {
      const o = document.createElement("option");
      o.value = p.id;
      o.textContent = p.name;
      sel.append(o);
    }
    if (editing && editing.pet) {
      if (![...sel.options].some(o => o.value === editing.pet)) {
        const o = document.createElement("option");
        o.value = editing.pet;
        o.textContent = editing.petName || editing.pet;
        sel.append(o);
      }
      sel.value = editing.pet;
    }
    if (!r || !r.ok) $(".petmsg").textContent = "（連不上 DesktopPet，現在只能選「有空的寵物」）";
  }).catch(() => {});

  $(".cond").addEventListener("change", () => {
    const c = $(".cond").value;
    $(".val").style.display = c === "below" || c === "above" || c === "contains" ? "" : "none";
  });
  $(".parent").addEventListener("click", () => {
    if (current && current.parentElement && current.parentElement !== document.body) choose(current.parentElement);
  });
  $(".again").addEventListener("click", again);
  $(".cancel").addEventListener("click", stop);
  $(".cancel2").addEventListener("click", stop);
  $(".go").addEventListener("click", async () => {
    if (!current) return;
    const type = $(".cond").value;
    const value = $(".val").value.trim();
    if ((type === "below" || type === "above") && !Number.isFinite(Number(value.replace(/,/g, "")))) {
      $(".msg").textContent = "請輸入一個數字。";
      return;
    }
    if (type === "contains" && !value) {
      $(".msg").textContent = "請輸入要等的文字。";
      return;
    }
    const petSel = $(".pet");
    const watch = {
      id: editing ? editing.id : undefined,
      url: editing && !repicked ? editing.url : location.href,
      selector: selectorOf(current),
      name: $(".name").value.trim() || document.title,
      live: mode() === "live",
      intervalMin: Number($(".interval").value),
      reload: $(".reload").checked,
      background: $(".background").checked,
      cond: { type, value: type === "below" || type === "above" ? Number(value.replace(/,/g, "")) : value || undefined },
      ignoreTime: $(".ignoreTime").checked,
      ignoreWords: $(".words").value,
      pet: petSel.value,
      petName: petSel.value ? petSel.options[petSel.selectedIndex].textContent : "",
      quiet: $(".quiet").checked,
      text: textOf(current),
    };
    try {
      const r = await chrome.runtime.sendMessage({ type: "watch-add", watch });
      if (!r || !r.ok) throw new Error("no reply");
      $(".msg").innerHTML = editing
        ? '<span class="ok">✔ 改好了！</span>'
        : '<span class="ok">✔ 開始盯了！變了的時候寵物會叫你。</span>（擴充功能的圖示裡可以看、改設定、不盯了）';
      setTimeout(stop, 1800);
    } catch (e) {
      $(".msg").textContent = "沒辦法加入：請重新載入擴充功能後再試一次。";
    }
  });

  function stop() {
    picking = false;
    document.removeEventListener("mousemove", onMove, true);
    document.removeEventListener("click", onClick, true);
    document.removeEventListener("mousedown", block, true);
    document.removeEventListener("mouseup", block, true);
    document.removeEventListener("keydown", onKey, true);
    host.remove();
    delete window.__desktoppetPicker;
  }

  if (editing) {
    $(".head").textContent = "改設定：" + (editing.name || "");
    $(".go").textContent = "儲存";
    $(".name").value = editing.name || "";
    root.querySelector(`input[name="mode"][value="${editing.live ? "live" : "timed"}"]`).checked = true;
    $(".interval").value = String(editing.intervalMin || 5);
    $(".reload").checked = editing.reload !== false;
    $(".background").checked = editing.background !== false;
    syncMode();
    $(".cond").value = (editing.cond && editing.cond.type) || "changed";
    $(".cond").dispatchEvent(new Event("change"));
    if (editing.cond && editing.cond.value !== undefined) $(".val").value = String(editing.cond.value);
    $(".ignoreTime").checked = editing.ignoreTime !== false;
    $(".words").value = (editing.ignoreWords || []).join(", ");
    $(".quiet").checked = !!editing.quiet;
    let el = null;
    try { el = document.querySelector(editing.selector); } catch (e) { el = null; }
    if (el) {
      el.scrollIntoView({ block: "center" });
      setTimeout(() => choose(el), 50);
    }
    else bar.firstChild.textContent = "DesktopPet：原本盯的東西找不到了，請重新點一下要盯的東西";
  }

  document.addEventListener("mousemove", onMove, true);
  document.addEventListener("click", onClick, true);
  document.addEventListener("mousedown", block, true);
  document.addEventListener("mouseup", block, true);
  document.addEventListener("keydown", onKey, true);
  window.__desktoppetPicker = { stop };
})();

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

$("save").addEventListener("click", async () => {
  const p = Number($("port").value);
  if (p > 0 && p < 65536) await chrome.storage.local.set({ port: p });
  check();
});

check();

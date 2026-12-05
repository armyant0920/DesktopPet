# 寵物小秘書：讓每隻寵物負責一份工作

![每隻寵物負責一份工作](images/jobs.gif)

每隻寵物同時負責**一份工作**，用動作告訴你現在怎麼了。不用讀字也看得懂：

| 狀態 | 寵物在做什麼 | 頭上的對話框 |
|---|---|---|
| 進行中 | 低頭專心工作，頭上冒「…」；不會睡覺，偶爾抬頭看看四周 | 一句話變了的時候顯示幾秒（滑鼠移過去也會顯示） |
| 需要你 | 跳起來揮手、冒「！」；一開始會往滑鼠的方向走一段，一分半之後安靜下來，只偶爾揮一下 | 一直顯示（橘色外框） |
| 完成 | 開心地跳一下 | 一直顯示，直到你看過 |
| 失敗 | 嚇一跳、冒汗 | 一直顯示，直到你看過 |

- **點寵物**：手上的工作在等你的話，等於「知道了」，並且**切到那個視窗**（Claude Code 的終端機、VS Code、claude.ai 的分頁）；已經在那個視窗了、或沒有視窗可以切的（指令、計時）就打開小卡。
- **點頭上的對話框**：打開**小卡**，看詳細內容（Claude 最後的回覆、指令的輸出…）、最近的紀錄，以及可以做的事：切過去、再跑一次、停止、開始下一段、收掉。
- **右鍵寵物 →「工作」**：看牠負責的工作、交代指令或計時、決定牠要不要自動接 AI 的工作。
- **系統匣 →「工作」**：所有的工作與負責的寵物、連接 Claude Code、安裝擴充功能、相關設定。
- 專注模式時寵物不會跳起來叫你，只有「需要你」「完成」「失敗」的對話框會顯示。

## 工作從哪裡來

### 1. Claude Code（每個 session 交給一隻寵物）

系統匣 →「工作」→「**連接 Claude Code…**」→ 看過要加上的設定 →「連接」。

- 會在 `%USERPROFILE%\.claude\settings.json` 加上 [hooks](https://code.claude.com/docs/en/hooks)：Claude Code 有動靜時（你送出提示、用了工具、要你核准、停下來等你、做完、出錯、session 結束）在背景執行 `DesktopPet.exe signal claude-code`。
  - 寫入前先備份成 `settings.json.desktoppet-日期時間.bak`；只加我們自己的項目，你原本的設定原封不動。
  - 用 `args`（不經過殼層）和 `async: true`（在背景跑，不會拖慢 Claude Code）。
  - 「移除連接」只拿掉我們加的項目。DesktopPet 搬了位置的話，再按一次「連接」更新路徑。
- **哪隻寵物負責**：新的 session 開始做事時，交給有空、而且勾著「自動接 AI 的工作」的寵物；同一個專案資料夾優先給上次負責的寵物。沒事的 session 不佔用寵物。
  - 寵物都在忙的話，會叫一隻**臨時小幫手**來（最多 2 隻，`jobs.maxHelpers`）；小幫手沒事做一分鐘就會離開，右鍵 →「工作」→「留下來」可以收養牠。
  - 看過、沒在做事超過 10 分鐘的工作，會把寵物讓給新的工作。
- **切過去**：送出提示的那一刻，DesktopPet 記下你正在打字的視窗（前景視窗）；其他時候從 Claude Code 的上層行程找終端機的視窗（Windows Terminal、VS Code…）。
- **怎麼拿到 Claude 的狀態與回覆**：不是讀終端機的畫面或輸出。Claude Code 每發生一件事，就執行一次 `DesktopPet.exe signal claude-code`，把這件事的內容寫成一個 JSON 交給它的**標準輸入**（stdin）：哪個 session、專案資料夾、哪種事件，以及事件本身的資料（用了哪個工具、要核准什麼、`Stop` 時最後一則回覆…）。`signal claude-code` 讀完、整理好就送給 DesktopPet，然後結束。
- **傳了什麼**：`signal claude-code` 在自己的行程裡把 hook 的內容整理成幾個欄位（專案名稱、狀態、一句話、最後的回覆最多 4000 字），只送給這台電腦上的 DesktopPet。工具的輸入（例如寫入的檔案內容）不會整包送出去。

| Claude Code 的事件 | 寵物 |
|---|---|
| `UserPromptSubmit`（你送出提示） | 進行中：「收到，開始做」 |
| `PostToolUse`（用了工具） | 進行中：「Bash：dotnet test」 |
| `PermissionRequest`、`Notification`（要你核准、等你回答） | 需要你 |
| `Stop`（這一輪做完） | 完成：最後回覆的第一行 |
| `StopFailure`（出錯） | 失敗 |
| `SessionEnd`（session 結束） | 工作收掉 |

### 2. claude.ai 網頁版（瀏覽器擴充功能，實驗中）

系統匣 →「工作」→「**claude.ai 擴充功能（實驗中）…**」會告訴你資料夾在哪裡：

1. Chrome 打開 `chrome://extensions`（Edge：`edge://extensions`）
2. 打開「開發人員模式」
3. 「載入未封裝項目」→ 選 `extensions\claude-web`（在 DesktopPet 的資料夾裡）

- 每個 claude.ai 對話是一份工作：回覆中 → 進行中；回覆完、而且你沒在看那個分頁 → 完成；出現「允許」按鈕（工具的權限）→ 需要你。你在看著那個分頁時回覆完，就直接變成沒事。
- 點寵物 → 擴充功能把那個分頁切到前面（幾秒內）。
- 擴充功能只讀 claude.ai 頁面上的狀態（有沒有在回覆、對話標題、最後一則回覆的開頭），只連到 `127.0.0.1`。工具列上的圖示可以看有沒有連上、改連接埠。
- **實驗中**：判斷方式依賴 claude.ai 的頁面結構，改版後可能會失靈（失靈時只是寵物沒反應，不會出錯）。分頁在背景很久之後，瀏覽器會放慢它的計時器，切換分頁可能要等比較久。

### 3. 任何程式、腳本（建置、備份、CI…）

```bat
DesktopPet.exe signal --job build --state working --text "建置中"
DesktopPet.exe signal --job build --state done --text "建置成功"
```

- `--state`：`working`（進行中）、`needs-you`（需要你）、`done`（完成）、`failed`（失敗）、`idle`
- 其他：`--title 標題`、`--text 一句話`、`--detail 詳細內容`、`--progress 0.5`（或 50）、`--group 分組`、`--ended`（工作結束）
- 同一個 `--job` 名字的回報更新同一份工作。完成、看過 10 分鐘後自動收掉。
- 也可以直接送 HTTP（只有這台電腦連得到）：

```bash
curl -X POST http://127.0.0.1:47213/v1/signal -H "Content-Type: application/json" -d "{\"job\":\"build\",\"state\":\"done\",\"text\":\"建置成功\"}"
```

### 4. 寵物替你跑指令

右鍵寵物 →「工作」→「**幫我跑指令…**」：

- 輸入指令（在 Windows 用 `cmd` 執行，例如 `dotnet test`、`npm run build`、`git pull`、`python backup.py`）、在哪個資料夾跑、最多跑幾分鐘。
- 可以設定每幾分鐘跑一次；什麼時候叫你：每次跑完／失敗的時候才叫／輸出和上次不一樣時才叫（適合「有新的東西就告訴我」）。
- 也可以按「**程式或腳本…**」選一個 `.bat`、`.cmd`、`.ps1`、`.py`、`.js`、`.vbs`、`.exe`：指令會自動填好（例如 `powershell -NoProfile -ExecutionPolicy Bypass -File "備份.ps1"`、`python "整理.py"`），資料夾設成腳本所在的資料夾。腳本裡面做什麼由腳本決定，DesktopPet 只檢查指令那一行。
- 執行時不開視窗，頭上顯示最新一行輸出；小卡裡看完整的最後 60 行。輸出一行一行判斷編碼：UTF-8，或系統的主控台字碼頁（繁體中文是 Big5），中文不會變亂碼。
- 寵物跑的指令、腳本多了兩個環境變數：DesktopPet 的資料夾加在 `PATH` 最後面（可以直接寫 `DesktopPet signal …` 回報進度），`DESKTOPPET` = DesktopPet.exe 的完整路徑。
- **有風險的指令**（刪除、搬移、覆寫檔案、格式化、關機、改登錄檔或系統設定、結束其他程式、`git push --force`／`reset --hard`、下載後直接執行、用系統管理員權限）會標出來：**每次執行前都會再問你一次，而且不能設定自動重複**。這只是提醒，不是防護；不確定的指令請不要執行。
- 指令存在 `settings.json` 的寵物設定裡（`pets[].command`），重新開啟 DesktopPet 後，設定了重複的指令會在一個間隔之後繼續跑。

### 5. 計時、番茄鐘

右鍵寵物 →「工作」→「計時」：5～60 分鐘、番茄鐘（專心 25 分鐘、休息 5 分鐘，四輪之後長休息 15 分鐘）、自訂（幾分鐘、提醒什麼）。

- 時間到 → 寵物跳起來叫你。點寵物 = 知道了；番茄鐘這時才開始下一段（不會在你沒注意到的時候自己跑完好幾輪）。

## 設定（`settings.json` 的 `jobs`）

| 欄位 | 預設 | 說明 |
|---|---|---|
| `enabled` | `true` | 接收本機的工作回報（Claude Code、擴充功能、其他程式）。關掉之後計時和指令還是可以用 |
| `port` | `47213` | 本機回報用的連接埠（被佔用時換一個，擴充功能的圖示裡也要改成一樣的） |
| `helpers` | `true` | 寵物都在忙時叫臨時小幫手 |
| `maxHelpers` | `2` | 同時最多幾隻小幫手（0～6） |
| `showWorkingText` | `true` | 進行中也短暫顯示一句話（關掉 = 只有需要你、完成、失敗時才顯示） |

每隻寵物（`pets[]`）：`acceptsAgents`（`false` = 不自動接 AI 的工作）、`command`（替你跑的指令）。

## 安全與隱私

- 回報伺服器**只在 127.0.0.1 上聽**，其他電腦連不到；`Host` 標頭必須是 127.0.0.1／localhost（擋 DNS rebinding）。
- 瀏覽器裡的一般網頁**不能**假冒回報：帶 `Origin` 的請求只接受瀏覽器擴充功能。
- 伺服器**只收狀態回報，不會因為收到任何請求而執行指令**。指令只有你自己在對話框裡輸入、按下「執行」才會跑。
- 送給 DesktopPet 的只有狀態與簡短的文字；什麼都不會送到網路上。
- 修改 Claude Code 的設定檔前會先給你看要加什麼、先備份，也可以一鍵移除。

## 疑難排解

- **連接了 Claude Code 但寵物沒反應**：
  - 確認系統匣 →「工作」→「接收工作回報」有打勾（沒有的話可能是連接埠被佔用，見記錄檔）。
  - 在 Claude Code 裡輸入 `/hooks` 看看有沒有 `DesktopPet.exe` 的項目；開著的 session 如果沒讀到新設定，重新開一個。
  - hook 的 `args` 欄位（不經過殼層、直接執行 DesktopPet.exe）需要新版的 Claude Code，舊版請先更新。
- **`DesktopPet.exe signal …` 沒反應**：這是給**你自己的** cmd、PowerShell、腳本用的（要在 DesktopPet.exe 所在的資料夾，或寫完整路徑）。放進「幫我跑指令」的話，預設在使用者資料夾執行，`.\DesktopPet.exe` 會找不到；改寫成 `DesktopPet signal …`（不加 `.\`）。要收掉一份工作也可以點對話框 →「收掉」。
- **寵物沒有切到正確的視窗**：在你送出下一個提示之後會更新成那時的前景視窗。
- **記錄檔**：`%LOCALAPPDATA%\DesktopPet\desktoppet.log` 會記下每份工作的狀態變化與負責的寵物；「顯示除錯圖層」左上角也會列出所有工作。

## 開發者

- 邏輯在 `src/DesktopPet.Core/Features/Jobs/`（純 C#、有單元測試 `tests/.../JobTests.cs`）：
  - `Job.cs`（狀態、回報 `JobSignal`）、`JobBoard.cs`（誰負責哪份工作）、`ClaudeHooks.cs`（hook 事件 → 狀態、安裝／移除設定）
  - `SignalServer.cs`（只在本機聽的小 HTTP 伺服器）、`JobRouter.cs`（路徑 → 回報）、`SignalPayloads.cs`（各種回報格式）
  - `CommandRunner.cs`（執行指令、`CommandSafety` 風險判斷）、`Countdown.cs`（計時、番茄鐘）
- 寵物的表現在 `Simulation/Pet.Work.cs`（`SetWork`）與 `WorkBehaviors.cs`（`WorkBehavior`、`CallBehavior`）；測試在 `PetWorkTests.cs`。範本 `_slime` 有 `work`、`call` 動畫與 `busy` 特效，品種可以覆寫。
- App 的部分在 `PetApp.Jobs.cs`、`UI/JobBubble.cs`、`UI/JobCard.cs`、`UI/CommandDialog.cs`、`UI/ClaudeHooksDialog.cs`、`Platform/SignalClient.cs`（`DesktopPet.exe signal …`）。
- 在模擬桌面上看寵物工作、叫你的樣子：

```bash
./petkit.sh sim --pets bobo,spark,wisp --seconds 40 --job 0:working,12:needs-you,30:seen,33:done,38:none --trace
```

- HTTP API（`/v1/…`）：`GET ping`、`POST signal`（任何程式）、`POST relay`（`signal claude-code` 用，只接受本機程式）、`POST web`（擴充功能；回覆 `{"focus":true}` = 請切到這個分頁）、`GET web/commands`（擴充功能來拿「切到這個分頁」的要求）。

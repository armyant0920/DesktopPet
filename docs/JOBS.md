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
- **右鍵寵物 →「工作」**：看牠負責的工作、交代指令或計時、決定牠要不要自動接回報來的工作。
- **系統匣 →「工作」**：所有的工作與負責的寵物、連接 Claude Code、安裝擴充功能、相關設定。
- 專注模式時寵物不會跳起來叫你，只有「需要你」「完成」「失敗」的對話框會顯示。

## 工作從哪裡來

### 1. Claude Code（每個 session 交給一隻寵物）

系統匣 →「工作」→「**連接 Claude Code…**」→ 看過要加上的設定 →「連接」。

- 會在 `%USERPROFILE%\.claude\settings.json` 加上 [hooks](https://code.claude.com/docs/en/hooks)：Claude Code 有動靜時（你送出提示、用了工具、要你核准、停下來等你、做完、出錯、session 結束）在背景執行 `DesktopPet.exe signal claude-code`。
  - 寫入前先備份成 `settings.json.desktoppet-日期時間.bak`；只加我們自己的項目，你原本的設定原封不動。
  - 用 `args`（不經過殼層）和 `async: true`（在背景跑，不會拖慢 Claude Code）。
  - 「移除連接」只拿掉我們加的項目。DesktopPet 搬了位置的話，再按一次「連接」更新路徑。
- **哪隻寵物負責**：新的 session 開始做事時，交給有空、而且勾著「自動接回報來的工作」的寵物；同一個專案資料夾優先給上次負責的寵物。沒事的 session 不佔用寵物。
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

### 2. 瀏覽器擴充功能：claude.ai、盯網頁、下載（實驗中）

系統匣 →「工作」→「**瀏覽器擴充功能（claude.ai、盯網頁、下載）…**」會告訴你資料夾在哪裡：

1. Edge 打開 `edge://extensions`（Chrome：`chrome://extensions`）
2. 打開「開發人員模式」（Edge 在左邊，Chrome 在右上角）
3. 按「**載入解壓縮**」（Chrome：「載入未封裝項目」）→ 選 `extensions\claude-web`（在 DesktopPet 的資料夾裡）
   - **不是**「套件擴充功能」（Chrome：「封裝擴充功能」）：那個只會做出 `.crx` 和 `.pem` 檔，不會安裝。
   - 裝好後在清單的「來自其他來源」看得到「DesktopPet 寵物小秘書」。
4. 按網址列旁的拼圖圖示 → DesktopPet 寵物小秘書 →「在工具列中顯示」（釘選），之後按它的圖示就有功能選單。

**已經裝過舊版的**：更新 DesktopPet 之後，在擴充功能頁面按它的「重新載入」↻（新版需要新的權限，瀏覽器可能會請你確認）。

**claude.ai**

- 每個 claude.ai 對話是一份工作：回覆中 → 進行中；回覆完、而且你沒在看那個分頁 → 完成；出現「允許」按鈕（工具的權限）→ 需要你。你在看著那個分頁時回覆完，就直接變成沒事。
- 點寵物 → 擴充功能把那個分頁切到前面（幾秒內）。
- 擴充功能只讀 claude.ai 頁面上的狀態（有沒有在回覆、對話標題、最後一則回覆的開頭）。
- **實驗中**：判斷方式依賴 claude.ai 的頁面結構，改版後可能會失靈（失靈時只是寵物沒反應，不會出錯）。分頁在背景很久之後，瀏覽器會放慢它的計時器，切換分頁可能要等比較久。

**盯網頁上的東西**（聊天訊息、價格、庫存、排隊人數、訂單狀態、後台的數字…）

1. 打開那個網頁 → 按工具列上的擴充功能圖示 →「**盯這個頁面上的東西…**」。第一次盯某個網站時，瀏覽器會請你允許擴充功能讀那個網站（只有那個網站）。
2. 滑鼠移到要盯的東西上會框起來，點一下選定（選得太小就按「選大一點」，例如聊天清單裡整個對象那一列）。
3. 設定：
   - **怎麼看**
     - **即時**（預設）：網頁自己會更新的（聊天、儀表板）。分頁開著時（放在背景也可以），網頁一變就叫你，通常不到一秒。分頁關掉時暫停，不會自己開分頁。
     - **定時**：每 1～180 分鐘看一次，可以先重新整理。要重新整理才會更新的網頁（價格、訂單狀態）用這個；分頁關掉時會在背景開一下、讀完就關掉。
   - **什麼時候叫我**：內容變了／數字變大／數字變小／數字低於…／數字高於…／出現某段文字。「低於」「高於」「出現文字」只在**剛變成**符合的那一次叫你，不會每次看都叫。
   - **只有時間、日期變了不算**（預設打勾）：「16:42 → 昨天」「3 分鐘前」這種變化不叫你。
   - **內容有這些字時不叫**：用逗號分開，例如 `已讀, 你:`（自己送出的訊息、已讀通知…）。
   - **交給**：挑一隻寵物負責（下拉選單列出畫面上的寵物）。牠有空時一定交給牠，就算牠沒勾「自動接回報來的工作」也一樣，所以可以讓一隻寵物**只負責**某個聊天對象；牠在忙時先交給別隻。沒有指定的話，同一個盯哨也會優先交給上次負責的寵物。
   - **安靜**：只顯示對話框，寵物照常活動、不跳起來（適合比較吵的群組）。
4. 符合條件時寵物會叫你，頭上的對話框直接顯示新的內容（最多三行；數字的條件顯示「1,250 → 1,180」），小卡裡有之前和現在的完整內容。點寵物 → 切到那個分頁（分頁關掉了就重新打開）。

- 你正在看著那個分頁時變了不會叫你（你已經看到了）。
- 網頁剛載入（或重新整理）的前幾秒只記下內容、不叫你，避免把「載入中」當成變化。
- 要登入的網站也可以：用的是你瀏覽器裡已經登入的狀態。登入過期、網頁改版而連續 3 次找不到那個東西時，寵物會冒汗告訴你。
- 擴充功能圖示裡可以看所有盯著的東西、「現在看一次」、「**改設定…**」（切到那個網頁、打開填好的設定面板）、「不盯了」。即時的分頁沒開時會寫「分頁沒開，暫停中」。
- 瀏覽器要開著才會盯。Edge 會讓放在背景太久的分頁「睡眠」，睡著的網頁不會更新：到 Edge 的「設定 → 系統與效能」把那個網站加進「永不讓這些網站進入睡眠狀態」。claude.ai 也一樣。
- **聊天網頁的建議設定**：選聊天清單裡某個對象那一列（名字＋最後一句）→ 即時、內容變了、只有時間變了不算、交給某隻寵物。想抓任何人的新訊息，就選整個對話清單（對話框會顯示變了的那一段）。

**下載**

- 下載超過 3 秒的檔案時，寵物顯示進度；下載完開心地叫你，點寵物 → 在資料夾裡顯示那個檔案。失敗也會叫你，你自己取消的不會。
- 不想要的話，在擴充功能圖示裡關掉「下載完成時叫我」。

擴充功能只連到 `127.0.0.1`（這台電腦上的 DesktopPet），工具列上的圖示可以看有沒有連上、改連接埠。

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
- 對話框會先檢查：找不到程式（例如沒裝 Python）、只有 Microsoft Store 的捷徑、或是**有視窗的程式**（例如 `excel.exe`）時會提醒你。
- 執行時不開視窗，頭上顯示最新一行輸出；小卡裡看完整的最後 60 行。輸出一行一行判斷編碼：UTF-8，或系統的主控台字碼頁（繁體中文是 Big5），中文不會變亂碼。
- 寵物跑的指令、腳本多了幾個環境變數：DesktopPet 的資料夾加在 `PATH` 最後面（可以直接寫 `DesktopPet signal …` 回報進度），`DESKTOPPET` = DesktopPet.exe 的完整路徑；Python 用的 `PYTHONUNBUFFERED=1`、`PYTHONIOENCODING=utf-8`（輸出馬上送到、中文和 emoji 不會出錯；你自己設過的不動）。
- **時間到或按「停止」**：結束指令和它底下的主控台程式，但**有視窗的程式不會被關掉**（從腳本裡開的 Excel、記事本…），你沒存檔的東西不會不見；小卡會寫「有視窗的程式沒有關：EXCEL」。
- 「最多跑幾分鐘」設 **0 = 不限**，給一直盯著的腳本用；勾「**DesktopPet 開啟時自動開始**」，開電腦、開 DesktopPet 後幾秒就開始跑。
- **有風險的指令**（刪除、搬移、覆寫檔案、格式化、關機、改登錄檔或系統設定、結束其他程式、`git push --force`／`reset --hard`、下載後直接執行、用系統管理員權限）會標出來：**每次執行前都會再問你一次，而且不能設定自動重複、自動開始**。這只是提醒，不是防護；不確定的指令請不要執行。
- 指令存在 `settings.json` 的寵物設定裡（`pets[].command`），重新開啟 DesktopPet 後，設定了重複的指令會在一個間隔之後繼續跑。

#### 腳本跟寵物說話：`::pet`

寵物跑的腳本只要**印出** `::pet` 開頭的一行，寵物就會照著做（不用呼叫任何程式；這些行不會出現在小卡的輸出裡）：

| 印出 | 寵物 |
|---|---|
| `::pet progress 40 正在壓縮` | 進度條 40%（也可以寫 `40%`、`0.4`），一句話「正在壓縮」 |
| `::pet text 下載第 3 個檔案`（或 `say`） | 換頭上的一句話 |
| `::pet title 每日備份` | 換標題 |
| `::pet needs-you 請插入隨身碟` | 跳起來叫你（腳本繼續跑） |
| `::pet done 有 3 筆新訂單` | 開心地叫你（腳本繼續跑） |
| `::pet failed 網站沒有回應` | 冒汗叫你 |
| `::pet working 檢查中` | 回到進行中 |
| `::pet idle 監控中` | 沒事：寵物照常活動，不顯示在忙 |

- 用過 `text`、`say` 之類的一句話之後，一般的輸出就不再蓋掉頭上的一句話。
- 腳本**結束**時還是照結束代碼決定完成（0）或失敗。
- 範例：

```bat
@echo off
echo ::pet title 每日備份
echo ::pet progress 10 複製文件
robocopy "%USERPROFILE%\Documents" "D:\備份\文件" /MIR /NJH /NJS
echo ::pet progress 80 壓縮
...
```

```powershell
Write-Output "::pet progress 50 整理中"
```

```python
print("::pet needs-you 請確認報表")   # 寵物跑的 Python 會自動設成不緩衝，這一行馬上就會送到
```

#### 長期盯哨：一直跑的腳本

「幫我跑指令」設定「最多跑幾分鐘 = 0（不限）」+「DesktopPet 開啟時自動開始」，腳本就可以一直跑、自己決定什麼時候叫你。例如每分鐘看一次網站有沒有活著（PowerShell）：

```powershell
while ($true) {
  try {
    $r = Invoke-WebRequest https://example.com/health -UseBasicParsing -TimeoutSec 10
    Write-Output "::pet idle 正常（$($r.StatusCode)）"
  } catch {
    Write-Output "::pet failed 網站沒有回應：$($_.Exception.Message)"
  }
  Start-Sleep -Seconds 60
}
```

- 同樣的方式可以盯 API 的數字、資料庫的筆數、資料夾裡的新檔案…：查詢的方法、帳號密碼都留在你的腳本裡，DesktopPet 只看 `::pet` 那幾行。
- 只想「每隔一段時間跑一次、結果變了才叫我」的話，不用自己寫迴圈：設定「每幾分鐘跑一次」+「輸出和上次不一樣時才叫」就好。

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

每隻寵物（`pets[]`）：`acceptsAgents`（`false` = 不自動接回報來的工作：Claude Code、claude.ai、瀏覽器盯哨、其他程式）、`command`（替你跑的指令：`command`、`workDir`、`timeoutMinutes`（0 = 不限）、`repeatMinutes`、`notify`、`autoStart`（DesktopPet 開啟時自動開始））。

## 安全與隱私

- 回報伺服器**只在 127.0.0.1 上聽**，其他電腦連不到；`Host` 標頭必須是 127.0.0.1／localhost（擋 DNS rebinding）。
- 瀏覽器裡的一般網頁**不能**假冒回報：帶 `Origin` 的請求只接受瀏覽器擴充功能。
- 伺服器**只收狀態回報，不會因為收到任何請求而執行指令**。指令只有你自己在對話框裡輸入、按下「執行」才會跑。
- 送給 DesktopPet 的只有狀態與簡短的文字；什麼都不會送到網路上。
- 擴充功能沒有「所有網站」的權限：盯某個網站時才請你允許那一個網站；只讀你點選的那個東西的文字。
- 修改 Claude Code 的設定檔前會先給你看要加什麼、先備份，也可以一鍵移除。

## 疑難排解

- **連接了 Claude Code 但寵物沒反應**：
  - 確認系統匣 →「工作」→「接收工作回報」有打勾（沒有的話可能是連接埠被佔用，見記錄檔）。
  - 在 Claude Code 裡輸入 `/hooks` 看看有沒有 `DesktopPet.exe` 的項目；開著的 session 如果沒讀到新設定，重新開一個。
  - hook 的 `args` 欄位（不經過殼層、直接執行 DesktopPet.exe）需要新版的 Claude Code，舊版請先更新。
- **`DesktopPet.exe signal …` 沒反應**：這是給**你自己的** cmd、PowerShell、腳本用的（要在 DesktopPet.exe 所在的資料夾，或寫完整路徑）。放進「幫我跑指令」的話，預設在使用者資料夾執行，`.\DesktopPet.exe` 會找不到；改寫成 `DesktopPet signal …`（不加 `.\`）。要收掉一份工作也可以點對話框 →「收掉」。
- **盯網頁一直說「找不到要盯的東西」**：網頁改版、要重新登入，或是那個東西要捲到下面才會載入。在擴充功能圖示裡「不盯了」，再重新選一次（選大一點的範圍比較不容易因為改版找不到）。
- **擴充功能圖示裡沒有「盯這個頁面上的東西」**：還在用舊版，請在擴充功能頁面按「重新載入」↻。
- **腳本的 `::pet` 沒反應**：那一行要以 `::pet` 開頭、後面空一格。寵物跑的 Python 已經自動設成不緩衝；其他語言（例如 C 的 `printf`、Node 寫到檔案）如果會緩衝輸出，要在印完後 flush，否則會等到程式結束才一起出現。
- **寵物沒有切到正確的視窗**：在你送出下一個提示之後會更新成那時的前景視窗。
- **記錄檔**：`%LOCALAPPDATA%\DesktopPet\desktoppet.log` 會記下每份工作的狀態變化與負責的寵物；「顯示除錯圖層」左上角也會列出所有工作。

## 開發者

- 邏輯在 `src/DesktopPet.Core/Features/Jobs/`（純 C#、有單元測試 `tests/.../JobTests.cs`）：
  - `Job.cs`（狀態、回報 `JobSignal`）、`JobBoard.cs`（誰負責哪份工作）、`ClaudeHooks.cs`（hook 事件 → 狀態、安裝／移除設定）
  - `SignalServer.cs`（只在本機聽的小 HTTP 伺服器）、`JobRouter.cs`（路徑 → 回報）、`SignalPayloads.cs`（各種回報格式）
  - `CommandRunner.cs`（執行指令、`CommandOptions`、`CommandSafety` 風險判斷）、`PetMarkers.cs`（`::pet` 那幾行）、`Executables.cs`（找程式、看是不是有視窗的程式）、`OutputLines.cs`（輸出的編碼）、`Countdown.cs`（計時、番茄鐘）
- 寵物的表現在 `Simulation/Pet.Work.cs`（`SetWork`）與 `WorkBehaviors.cs`（`WorkBehavior`、`CallBehavior`）；測試在 `PetWorkTests.cs`。範本 `_slime` 有 `work`、`call` 動畫與 `busy` 特效，品種可以覆寫。
- App 的部分在 `PetApp.Jobs.cs`、`UI/JobBubble.cs`、`UI/JobCard.cs`、`UI/CommandDialog.cs`、`UI/ClaudeHooksDialog.cs`、`Platform/SignalClient.cs`（`DesktopPet.exe signal …`）、`Platform/ProcessTree.cs`（停止指令時留下有視窗的程式）。
- 擴充功能在 `extensions/claude-web`：`background.js`（claude.ai、下載、盯網頁：即時盯哨的觀察者 `liveWatch`、定時的排程、比較規則 `triggered`）、`picker.js`（在網頁上點選要盯的東西、改設定；按了按鈕才放進那個分頁）、`popup.html`／`popup.js`。
- 在模擬桌面上看寵物工作、叫你的樣子：

```bash
./petkit.sh sim --pets bobo,spark,wisp --seconds 40 --job 0:working,12:needs-you,30:seen,33:done,38:none --trace
```

- HTTP API（`/v1/…`）：`GET ping`、`POST signal`（任何程式）、`POST relay`（`signal claude-code` 用，只接受本機程式）、`POST web`（擴充功能；回覆 `{"focus":true}` = 請切到這個分頁）、`GET web/commands`（擴充功能來拿「切到這個分頁」的要求）、`POST watch`（擴充功能的盯網頁與下載：`{"watch":"el-…","title","state","text","detail","progress","ended","pet","quiet"}`；`pet` = 交給哪一種寵物，空字串 = 不指定；`quiet` = 只顯示對話框）、`GET pets`（畫面上的寵物，擴充功能讓你挑「交給」誰）。

# DesktopPet 桌面寵物

在 Windows 桌面上養一群像素史萊姆。牠們會在整個桌面上跑跳，**把桌面圖示當成平台**（跳上去、站在上面、被擋住），可以被抓起來丟、被摸摸、被戳到頭暈；專心工作時一鍵隱藏或讓牠們睡覺。

![全部的史萊姆](docs/images/lineup.gif)

| 名字 | id | 特色 |
|---|---|---|
| 啵啵 | `bobo` | 經典蘇打果凍，身體裡冒氣泡，好奇心旺盛 |
| 芽芽 | `sprout` | 頭上長嫩芽，葉子會隨動作甩動 |
| 熔熔 | `magma` | 又重又懶的岩漿史萊姆，裂縫一明一暗發光，會冒火星 |
| 冰冰 | `frost` | 冰晶史萊姆，在地上溜冰滑行 |
| 霹霹 | `spark` | 帶電、跳得又高又快，會衝刺 |
| 麻糬 | `mochi` | 軟 Q 的大麻糬，動作慢、愛睡、晃很久 |
| 飄飄 | `wisp` | 幽靈史萊姆，在空中飄，裙擺會波動 |
| 星星 | `cosmo` | 身體裡裝著星空，會瞬間移動 |

> 這一族史萊姆是本專案原創的造型，不是任何遊戲角色的複製品。

## 實用功能

- **搜尋檔案**（`Ctrl+Alt+S`，或右鍵寵物 →「幫我找檔案…」）：搜尋框會出現在寵物旁邊，打字立刻出結果。
  - 掃描桌面、文件、下載、圖片、影片、音樂、OneDrive（可在 `settings.json` 的 `features.searchFolders` 加資料夾），跳過 `node_modules`、`.git`、`bin`、`obj` 這類資料夾。
  - 多個關鍵字用空白分開（全部都要符合）；`.pdf` 這種寫法只找該副檔名，例如 `報告 .pdf`。
  - `↑` `↓` 選擇、`Enter` 開啟、`Ctrl+Enter` 開啟所在資料夾、`Esc` 關閉；右鍵可以複製路徑。
  - 不依賴 Windows Search 服務；索引只存在記憶體裡，超過 2 分鐘再打開時會在背景更新。
- **整理桌面**（系統匣或右鍵寵物 →「整理桌面…」）：先列出每個檔案會被移到哪裡，確認後才搬。
  - 依類型分到 `桌面\桌面收納\圖片`、`文件`、`試算表`、`簡報`、`壓縮檔`、`安裝檔`、`影音`、`程式碼`、`其他`。
  - 預設不動資料夾和捷徑（可勾選）；可以取消勾選不想動的檔案。
  - **絕對不刪除檔案**；同名檔案自動改名成「報告 (2).docx」。
- **把檔案拖給寵物**：從桌面或檔案總管把檔案拖到寵物身上，牠會停下來接住，放開後自動收進對應的分類資料夾。
- **復原上次整理**：每次整理都會留下紀錄（`%APPDATA%\DesktopPet\organize-history`），一鍵把檔案放回原位；可以一直往前復原。
- 收納資料夾的位置可以在 `settings.json` 的 `features.organizeFolder` 修改（相對路徑 = 在桌面上，也可以寫完整路徑）。

## 寵物本體

- **整個桌面都是活動範圍**：工作列上緣是地板；桌面圖示是可以站上去的平台，也會擋路。被視窗蓋住的圖示不算數。支援多螢幕、不同 DPI。
- **互動**：左鍵點一下會開心、連點會頭暈；拖曳可以抓起來，放開時可以「丟」出去；滑鼠在身上來回移動 = 摸摸（冒愛心）；牠們的眼睛會跟著滑鼠轉。
- **不打擾**
  - `Ctrl+Alt+H` 隱藏/顯示全部（隱藏時完全停止運算，不耗 CPU）
  - `Ctrl+Alt+F` 專注模式：寵物原地睡覺、變半透明、滑鼠直接穿透
  - `Ctrl+Alt+J` 把寵物叫到滑鼠旁邊
  - `Ctrl+Alt+S` 搜尋檔案（寵物隱藏時也能用）
  - 全螢幕程式（遊戲、簡報、影片）執行時自動隱藏
  - 全部睡著時自動降到 20 FPS
- **大小**：小 / 中 / 大 / 特大，可以全部一起調或個別調（右鍵選單）。
- **熱重載**：存檔 `pet.json` 後，桌面上的寵物馬上換成新的樣子和動作。
- **petkit 工具**：不用開 Windows 也能把寵物動畫輸出成 PNG/GIF、在模擬桌面上跑 AI，方便人和 AI 一起製作新寵物。

## 執行

需求：Windows 10 1809 以上（或 Windows 11）、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或 .NET 10 SDK）。

```bash
git clone https://github.com/armyant0920/DesktopPet.git
```

```bash
cd DesktopPet
```

```bash
dotnet run --project src/DesktopPet.App -f net8.0-windows
```

或是用 Visual Studio 2022 開 `DesktopPet.sln`，把 `DesktopPet.App` 設為啟動專案。

要產生可以直接執行的資料夾（裝了 .NET 8 Desktop Runtime 的電腦都能跑）：

```bash
dotnet publish src/DesktopPet.App -f net8.0-windows -c Release -o publish
```

### .NET 8 / .NET 10

所有專案一律支援 .NET 8。用 .NET 10 SDK 建置時會**同時**產出 `net8.0` 與 `net10.0` 兩個版本；只裝 .NET 8 SDK 的電腦也能正常建置（只產出 `net8.0`）。程式碼固定使用 C# 12，兩邊行為一致。

### 操作

| 動作 | 效果 |
|---|---|
| 左鍵點寵物 | 開心；1.6 秒內點 4 下會頭暈；睡著時會叫醒 |
| 拖曳寵物 | 抓起來（會晃）；放開時依滑鼠速度丟出去 |
| 滑鼠在寵物身上來回移動 | 摸摸 |
| 右鍵點寵物 | 找檔案、整理桌面、換種類、調大小、去睡覺、移除… |
| 把檔案拖到寵物身上 | 自動分類收進「桌面收納」（可在設定關閉） |
| 系統匣圖示 | 搜尋、整理、復原、新增寵物、寵物工作室、設定、開發者工具；左鍵雙擊 = 隱藏/顯示 |
| 右鍵寵物 →「編輯這隻…」 | 用寵物工作室打開這隻寵物 |

快捷鍵若和其他程式衝突（例如 JetBrains IDE 的 `Ctrl+Alt+S`），可在 `settings.json` 的 `hotkeys` 修改，清空字串 = 不註冊。

設定存在 `%APPDATA%\DesktopPet\settings.json`（快捷鍵、FPS 上限、專注模式透明度…都可以改）；記錄檔在 `%LOCALAPPDATA%\DesktopPet\desktoppet.log`。

## 製作新的寵物

### 寵物工作室（不用寫程式）

系統匣 →「寵物工作室」，或在寵物上按右鍵 →「編輯這隻…」。

- **左邊**：寵物清單。「內建寵物」只能看；選一隻按「以這隻為基礎做新寵物」，就會在「我的寵物」多一隻可以改的。
- **中間**：即時預覽，用真正的引擎播放。可以輪播常用動作或指定一段動畫、換背景（深色背景方便檢查外框）、按「模擬測試」讓牠在假桌面上跑 30 秒找問題。
- **右邊**：
  - 「外觀與個性」：顏色（**一鍵配色**：選一個主色，自動產生陰影、亮部、外框和看得清楚的眼睛顏色）、身體形狀、果凍感、臉、移動方式、個性。粗體的欄位是這隻寵物自己改過的，按 ↺ 恢復成繼承的值。
  - 「JSON（進階）」：直接編輯 pet.json，打完字會自動套用到預覽。
- **儲存**（`Ctrl+S`）前會先模擬檢查；存檔後桌面上同種類的寵物會立刻換成新樣子。「放到桌面」把牠加到桌面上。

自己做的寵物存在 `%APPDATA%\DesktopPet\pets\<id>\pet.json`，檔案裡只記和「基礎寵物」不同的地方。刪除的寵物不會真的刪掉，而是移到 `%APPDATA%\DesktopPet\pets-trash\`，想救回來就把資料夾搬回 `pets\`。

> 工作室和 `petkit set` 存檔時會重新排版 pet.json，檔案裡的 `//` 註解會不見；想保留註解就用文字編輯器改。

### 用 petkit（文字檔 + 命令列，適合 AI 協作）

寵物是純文字的 JSON（`pets/<id>/pet.json`），用 `extends` 繼承範本後只要寫不一樣的部分：

```bash
./petkit.sh new jelly --from bobo --name 果凍 --color "#e0609a"
```

`--color` 和工作室的一鍵配色一樣，依主色自動配好整組顏色。改欄位可以直接改 JSON，或用和工作室相同邏輯的 `set`（和繼承來的值一樣時會自動省略，存檔前先模擬檢查）：

```bash
./petkit.sh set jelly body.peak=0.7 movement.mode=slide face.blush.always=true
```

```bash
./petkit.sh validate jelly
```

```bash
./petkit.sh render jelly
```

Windows 上用 `petkit` 代替 `./petkit.sh`。`render` 會在 `preview/jelly/` 輸出每段動畫的 GIF 和逐格 PNG，`sheet` 輸出一張總覽圖，`sim` 讓寵物在模擬桌面上跑真正的 AI 並錄成 GIF。

![動畫總覽](docs/images/bobo/sheet.png)

- 格式說明：[docs/PET_FORMAT.md](docs/PET_FORMAT.md)
- 給 AI 協作者的工作流程：[AGENTS.md](AGENTS.md)
- JSON Schema：[pets/pet.schema.json](pets/pet.schema.json)（VS Code 會自動提示欄位）

自己做的寵物可以放在 `%APPDATA%\DesktopPet\pets\`（同 id 會覆蓋內建的），或在 `settings.json` 的 `extraPetFolders` 加上任何資料夾。petkit 加上 `--user` 會一起載入工作室做的寵物，`--extra <資料夾>` 載入其他資料夾。

## 專案結構

```
pets/                     寵物定義（JSON）＋ schema
src/DesktopPet.Core/      跨平台核心：像素繪製、動畫、物理、行為 AI、定義檔載入（不依賴 UI）
  Features/               實用功能的邏輯：檔案分類、整理/復原（Organizer）、檔名索引（FileIndex）
  Editing/                編輯寵物的邏輯（PetDraft、一鍵配色、欄位清單）：寵物工作室和 petkit set 共用
src/DesktopPet.App/       Windows 程式：分層視窗、系統匣、快捷鍵、讀取桌面圖示、搜尋與整理視窗、寵物工作室
src/DesktopPet.Tools/     petkit 命令列工具（驗證、輸出 PNG/GIF、模擬）
tests/                    單元測試（含「所有內建寵物都能載入、模擬 2 分鐘不出錯」）
docs/                     文件與圖片
```

技術重點：

- 每隻寵物是一個 Win32 **逐像素透明分層視窗**（`UpdateLayeredWindow`），透明的地方滑鼠直接穿透到桌面；畫面沒變時只移動視窗、不重送像素。
- 影格節拍用高解析度可等待計時器（`CREATE_WAITABLE_TIMER_HIGH_RESOLUTION`）在背景執行緒產生，比一般 Timer 平順。
- 圖示是否被視窗擋住：在圖示上取 5 個點用 `WindowFromPoint` 檢查，忽略看不見的（cloaked、幾乎全透明的）視窗。
- 桌面圖示位置透過 Shell 的 COM 介面（`IFolderView`）向 Explorer 查詢，在背景執行緒每 1.2 秒更新一次。
- 史萊姆的身體是**程式生成的像素圖**（超橢圓 + 四階光影 + 受光外框），所以壓扁、拉長、傾斜、果凍彈跳都是真的變形，不是預先畫好的幾張圖；臉、配件、特效則是手繪的小像素圖（stamp）。

## 路線圖

- **M1（完成）**：桌面寵物本體、8 種史萊姆、互動、專注模式、petkit、熱重載。
- **M3（進行中）**：✔ 搜尋檔案、✔ 整理桌面 + 復原、✔ 把檔案拖給寵物收納；接下來：提醒／番茄鐘、自訂分類規則。
- **M2（進行中）**：✔ 寵物工作室（即時預覽、一鍵配色、形狀與個性滑桿、JSON 編輯）；接下來：關鍵影格曲線編輯、更多寵物種類（非史萊姆的骨架）、站在視窗標題列上。

## 已知限制

- 只支援 Windows（核心與 petkit 是跨平台的）。
- 整理桌面只會搬「你的桌面」資料夾裡的東西；「公用桌面」（所有使用者共用的捷徑）需要系統管理員權限，不會動。
- 跨磁碟的資料夾不會被搬移（只搬檔案），以免搬到一半出問題。
- 寵物從一個螢幕移到不同 DPI 的螢幕時，大小以主螢幕為準。
- 桌面圖示框線若對不準（極少數縮放設定），可在系統匣 →「開發者」→「顯示除錯圖層」確認，並在 `settings.json` 的 `iconCalibration` 微調。

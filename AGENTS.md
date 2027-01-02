# 給 AI 協作者的指南（AGENTS.md）

這份文件寫給參與這個專案的 AI（以及人類）。專案擁有者主要用繁體中文溝通；程式碼註解、文件、使用者看到的文字一律用**繁體中文**。

## 專案是什麼

Windows 桌面寵物。核心（`src/DesktopPet.Core`）是跨平台的純 C#，負責像素繪製、動畫、物理、行為 AI；Windows 程式（`src/DesktopPet.App`）只負責視窗、滑鼠、桌面圖示。**寵物的外觀與動作全部寫在 `pets/<id>/pet.json`**，不需要改 C# 就能做新寵物。

```
pets/_slime/pet.json     史萊姆範本（所有史萊姆都 extends 它）
pets/<id>/pet.json       各品種：只寫和範本不同的地方
pets/pet.schema.json     JSON Schema
docs/PET_FORMAT.md       欄位完整說明（必讀）
src/DesktopPet.Core/     引擎（Rendering/SlimeRig.cs 畫身體、Simulation/ 物理與行為）
src/DesktopPet.Tools/    petkit 命令列工具
src/DesktopPet.App/      Windows 程式
tests/                   xUnit 測試
```

## 你看得到自己做的東西

即使你在 Linux 容器裡、沒有螢幕，也能用 petkit 把動畫輸出成圖片**自己看**。製作或修改寵物時，**一定要看輸出的圖**再決定下一步，不要只憑 JSON 想像。

```bash
./petkit.sh validate <id>                 # 1. 檢查格式 + 實際模擬 60 秒
./petkit.sh render <id> --anim idle,walk  # 2. 每段動畫 → preview/<id>/<動畫>.gif + 逐格 PNG（橫排）
./petkit.sh sheet <id>                    # 3. 所有動畫一張總覽圖 preview/<id>/sheet.png
./petkit.sh lineup                        # 4. 和其他寵物排在一起比較大小、色調
./petkit.sh sim --pets <id> --seconds 30 --cursor --trace   # 5. 在模擬桌面跑真正的 AI，看行為是否合理
./petkit.sh sim --pets <id> --windows 3 --home --move-windows --trace   # 6. 爬資料夾視窗、住在資料夾裡、視窗被拖動
./petkit.sh sim --pets all --typing --area right --trace                # 7. 打字時讓路、活動範圍
./petkit.sh sim --pets all --area 0.15:0.85 --throw --trace             # 8. 寵物之間：保持距離、撞到、撞飛、彈開
./petkit.sh sim --pets bobo,spark --job 0:working,8:needs-you,20:seen,24:done --trace   # 9. 寵物替你工作、叫你、完成
```

- Windows 上用 `petkit` 取代 `./petkit.sh`。
- `--scale 8` 放大看細節；`--bg "#202020"` 換深色背景檢查外框。
- 逐格 PNG 是「一段動畫的所有影格橫排」：檢查形狀是否連貫、有沒有跳格、表情切換的時機。
- 如果你的環境能讀圖片，請直接打開 PNG 看；如果不能，至少確認 `validate` 通過，並用 `sim --trace` 的文字記錄檢查行為。

## 工作流程

1. 讀 `docs/PET_FORMAT.md`，再讀範本 `pets/_slime/pet.json` 和一兩個現有品種（例如 `spark`、`mochi`）。
2. 新寵物：`./petkit.sh new <id> --from <最像的現有品種> --name <中文名> [--color #主色]`，再修改。
   - `--color` 依主色自動產生整組調色盤（陰影往藍紫、亮部往黃偏移，身體偏暗時眼睛自動用亮色）。
   - 改欄位可以直接編輯 JSON，或用 `./petkit.sh set <id> body.peak=0.7 movement.mode=slide color=#5fd3b0`：和繼承值相同會自動省略、存檔前先模擬檢查。`set` 會重新排版並移除 `//` 註解，檔案有註解時要加 `--force`。
   - 想要別的品種的花紋、配件、特效，或換眼睛／嘴巴樣式：`./petkit.sh deco <id> +spark.acc.bolt +magma.pattern eyes=bean mouth=cat`（`./petkit.sh deco` 列出全部）。像素圖與顏色會自動複製、處理字元衝突，不要手動複製。
   - 自己畫新的眼睛、嘴巴、花紋、配件、特效：`./petkit.sh draw <id> acc ..H../.HhH./..K../..K.. --label 小花`（`./petkit.sh draw <id>` 列出可以改畫的東西，`--edit <編號>` 改畫、`--remove <編號>` 拿掉）。半閉／閉上的眼睛、配件的左右傾斜會自動產生；名稱、對齊點、清理都交給它，比手寫 `stamps` 不容易出錯。
   - 使用者用「寵物工作室」做的寵物在 `%APPDATA%\DesktopPet\pets`：petkit 加 `--user` 載入；其他資料夾用 `--extra <dir>`。
3. 小步修改 → `validate` → `render`/`sheet` → **看圖** → 再修改。一次改一個面向（先形狀與顏色，再表情，再動畫節奏，最後特效）。
4. 完成前：
   - `./petkit.sh validate` 全部通過（0 個錯誤）
   - `dotnet test` 通過（會自動模擬每隻寵物 2 分鐘，抓 NaN、飛出螢幕等問題）
   - `./petkit.sh lineup` 看一下和大家擺在一起是否協調
5. 交付時附上 `sheet.png` 或 GIF 給使用者看。

## 美術方向

- **原創**：可以參考經典遊戲的「品質與手感」，但不要複製任何現有角色的造型、名字或配色組合。
- 光源固定在**左上方**；身體四階光影由程式產生，只要調 `palette` 的 `1 2 3 4` 和 `thresholds`。
- 外框用比身體最暗色更暗、帶一點色相的顏色（不要純黑）；`outlineLit` 用較亮的外框做出 sel-out 效果。
- 臉要在 1 倍大小下也看得清楚：眼睛和身體的明度差要夠大（熔熔的身體偏暗，所以臉用亮黃色）。
- 身體裡的東西（泡泡、星星）、花紋、特效**不要蓋住臉**。
- 剪影要有辨識度：用 `body` 的形狀參數（`peak`、`sag`、`topPower`）和頭頂配件區分品種，而不只是換顏色。

## 動畫原則（讓動作「活起來」的關鍵）

- **壓扁與拉長要保持體積**：`squashY` 0.8 時 `squashX` 約 1.15～1.2。
- **預備動作**：跳之前先蹲（`jump_prep`），衝刺之前先往後縮。
- **跟隨與重疊**：配件用 `spring` 慢半拍；落地用 `events` 的 `jiggle` 讓身體晃幾下，不要在關鍵影格裡手動畫每一下回彈。
- **緩動**：離開用 `out`、接近停止用 `in`、來回擺動用 `sine`、誇張的回彈用 `back`。幾乎不要用 `linear`。
- **節奏有個性**：重的寵物（熔熔、麻糬）慢、晃很久（`jiggle.damping` 小、`rate` < 1）；輕的（霹霹）快、俐落。
- **hop 型走路靠 `drive`**：跳在空中時 `drive` 大、落地時 0，看起來才是「一跳一跳」而不是滑行。
- `fps` 設 10～15 可以有手繪的格數感，但身體位移仍然是 60 FPS 平滑的；一般動作不需要設。
- 表情的切換點放在動作的轉折（蹲到最低時閉眼、彈起來時睜眼）。

## 程式碼慣例

- C# 12、`Nullable` 開啟；所有專案都要能用 **.NET 8** 建置（不要用 C# 13/14 語法或 .NET 9+ 才有的 API）。
- `DesktopPet.Core` 不可依賴任何 UI 或 Windows API，也不加 NuGet 套件。
- 由平台、螢幕、寵物大小算出來的範圍用 `MathX.ClampOrMiddle`，不要用 `Math.Clamp`：平台可能比寵物窄（單獨一個桌面圖示）、剛從待機醒來時 Windows 可能暫時回報 0 大小的螢幕，`Math.Clamp` 在下限大於上限時會丟例外。測試在 `RobustnessTests`。
- 新的行為：在 `Simulation/Behaviors.cs` 繼承 `Behavior`，用 `yield return` 寫成一步一步的流程，然後在 `BehaviorRegistry` 註冊名稱；`pet.json` 的 `brain` 就能用。
  - 行為、步驟丟出例外時 `Brain` 會停掉它、記在 `Brain.LastError`（App 用 `TakeError` 寫進記錄），下一格改做別的；App 的 `Frame` 也是每隻寵物各自 try/catch（`FramePet`／`PetFailed`）。**不要讓一隻寵物的錯誤停住所有寵物。**
  - 「等落地之後才換下一件事」（`_airInterrupt`）只在真的在空中時等；被直接放到平台上（`Warp`、`PlaceOnFloor`）時 `Pet.Update` 會自己解開。測試在 `RobustnessTests`。
- 和資料夾視窗有關的在 `Simulation/WindowBehaviors.cs`：爬牆的步驟（`GrabWall`、`ClimbTo`、`PullUp`、`HangAt`）、規劃路線的 `ClimbPlanner`、行為 `climbWindow` `peekEdge` `nibble`、住在資料夾裡的寵物回家（`HomeBehavior`）。
  - 視窗是 `World.Windows`（`WindowSurface`）：頂邊變成 `PlatformKind.Window` 的平台、左右兩側變成 `Wall`。被擋住的部分由 `TopExposed` 等區段描述（相對於視窗外框）。
  - 寵物有四種狀態：站著／在空中／抓著牆（`Clinging`）／由步驟直接控制位置（`Scripted`，不跑物理）。在步驟裡要放手時用 `LetGo`、`TumbleOff`，**不要**在步驟裡呼叫 `Brain.Interrupt`。
  - 住在資料夾裡：`Pet.HomeKey`（資料夾路徑的 key）、`HomeWindow`、`AtHome()`、`MoveInto()`、`ArriveHome()`。
  - 測試在 `tests/.../WindowTests.cs`；`TestDesktop.WindowMover` 會模擬使用者拖動、縮放、最小化視窗。
- 寵物在哪一層（`PetApp.Windows.cs` 的 `KeepZOrder`／`LayerOf`）：平常緊貼在桌面（`ZOrder.DesktopHost`）上面，所有視窗都在牠前面；被拖著、剛丟出去、在叫你（`WantsYou`）、「叫過來」之後（`PetHost.FrontUntil`）在最上層；住在資料夾裡的緊貼在家上面、站在工作的視窗上的緊貼在那個視窗上面。頭上的對話框用 `JobBubble.FollowLayer` 跟著寵物。設定 `alwaysOnTop` 是舊的做法（永遠在最上層）。**要讓寵物不擋到使用者，先想「放在哪一層」，不要再加偵測。**
- 打字時讓路與活動範圍（`Simulation/KeepClear.cs`、`Pet.Limits.cs`、`LimitBehaviors.cs`）。打字讓路只在 `alwaysOnTop` 時動作（`PetApp.MakesWay`；平常寵物在視窗後面，`TypingWatcher` 和滾輪的背景執行緒都不跑）：
  - App 只負責找出打字的位置（`Platform/TypingWatcher.cs`：「有輸入但滑鼠沒動」+ 系統的文字插入點；**不讀按鍵、不裝鍵盤掛鉤**。點擊、移動滑鼠後 0.3 秒內的輸入不算；滾輪由 `WheelWatcher` 用滑鼠的原始輸入分辨；沒有插入點時只用「點在前景視窗上的最後位置」猜，點在 DesktopPet 自己視窗上的不算，也不用滑鼠位置猜），交給 `TypingTracker`（停手後維持幾秒、連續打字時合併範圍）→ `World.KeepClear`。範圍怎麼算在 `TypingZone`（純函式，有測試）。
  - 擋到的寵物：`Pet.InTheWay`、`Pet.Fade`（App 拿來調透明度與滑鼠穿透），由 `Pet` 直接打斷目前的行為改做 `MakeWayBehavior`。
  - `Pet.Area`（螢幕 x 範圍）；`ActiveArea` 是實際生效的範圍（住在資料夾裡、家開著時是 null）。在外面時 `Brain` 會先排 `ReturnToAreaBehavior`。
  - 走路、漂浮時由物理層擋住（`CrossesLimit`）；新的行為挑目標時用 `SafeWalkTarget`／`SafeFloatTarget`／`InArea`／`WouldBeInTheWay`。讓路、回範圍、回家的行為把 `KeepsToArea` 設成 false。
  - 測試在 `tests/.../KeepClearTests.cs`；`TestDesktop.SmokeTest` 也會隨機開關打字範圍與活動範圍。
- 寵物和寵物（`Simulation/Pet.Social.cs`、`SocialBehaviors.cs`）：
  - 一起活動的寵物在 `World.Pets`（App 每一格用 `World.SetPets` 更新，住在資料夾裡、家沒開著的不算；petkit 和測試要自己呼叫）。
  - 保持距離：`CrowdedBy`、`UncrowdedWalkTarget`（走路的目標不停在別人身上）、`RoomNearby`；停著疊在一起時 `Brain` 先排 `MakeRoomBehavior`，發呆中疊在一起超過一秒也會（`UpdateCrowding`）。
  - 撞到：物理層的 `MoveHorizontal` 在走路「這一步才碰到」時呼叫 `TryBump`（機率與冷卻在 brain 的 `"bump"` 設定，`BehaviorRegistry.IsConfigOnly`），這一格結束時開始 `BumpBehavior`、對方 `BumpedBy`。做 `Behavior.Important` 為 true 的事時不會撞（讓路、回家、回範圍、被摸、抓牆…新的重要行為也要設）。
  - 丟過去：`_thrown` 時 `KnockNeighbors`（從旁邊 = `KnockedBy` 撞飛、從上面 = `SquashedBy` + 自己彈開）；跳下來落在別人身上 `SquashNeighbors`。
  - 測試在 `tests/.../SocialTests.cs`；`TestDesktop.SmokeTest` 會放一隻同種的同伴，也會把寵物往牠身上丟。
- 新的動畫通道：`DefinitionParser.NumericChannels` + `Pet.BuildPose()` + `SlimeRig`。
- 編輯寵物的邏輯在 `DesktopPet.Core/Editing/`：`PetDraft`（只寫和父定義不同的欄位、有錯誤時保留上一個好的定義）、`PaletteGenerator`（一鍵配色）、`EditorFields`（工作室右邊的欄位清單）、`Decorations`（裝飾目錄與混搭：複製像素圖、調色盤字元衝突時改字元、拿掉時清理）、`FaceStyles`（眼睛與嘴巴樣式，像素圖在範本 `_slime`）、`PixelArt`（可以編輯的像素圖：畫筆、填色、翻轉、和 stamp 互轉）與 `Drawings.cs` 的 `Drawing`（自己畫：讀出寵物身上的東西、寫回去時決定像素圖名稱、自動眨眼與傾斜、清掉沒用到的；工作室的像素編輯器 `UI/Studio/PixelEditorDialog.cs` 和 `petkit draw` 共用，測試在 `DrawingTests`，`EverythingOnEveryPetCanBeRedrawn` 會把每隻寵物身上的每樣東西打開再寫回去）。工作室的視窗只負責顯示；要加新的可調欄位，在 `EditorFields.All` 加一行，`EditorFieldTests` 會自動把滑桿拉到兩端跑模擬；新品種的裝飾不用寫程式，加上 `"label"` 就會出現在混搭清單，`DecorationTests` 會自動把每個裝飾加到每隻寵物身上測試。
- 寵物小秘書（`Features/Jobs/`，說明在 `docs/JOBS.md`）：
  - 每隻寵物同時負責一份工作；`JobBoard` 決定誰負責（AI 的工作自動分給有空的寵物，指令與計時指定給某隻）。回報都是 `JobSignal`（`State` 是 null = 狀態不變）。
  - 來源：Claude Code 的 hooks（`ClaudeHooks`；`DesktopPet.exe signal claude-code` 在自己的行程裡整理成 `SignalPayloads.ToRelay` 再送出）、瀏覽器擴充功能（`extensions/claude-web`：claude.ai 走 `/v1/web`；盯網頁走 `/v1/watch` → `JobKind.Watch`，點寵物時由擴充功能的 `/v1/web/commands` 切分頁）、其他程式（`signal --job …`、POST `/v1/signal`）。
  - 擴充功能**不要求所有網站的權限**：盯某個網站時才從 popup 用 `optional_host_permissions` 請使用者允許那個網站，`picker.js` 用 `scripting.executeScript` 在按了按鈕之後才放進分頁。
  - 盯網頁有兩種：即時（`live`：用 `scripting.executeScript` 把 `liveWatch` 放進開著的分頁，`MutationObserver` 一變就送 `watch-live`；網頁載入的前 5 秒只記下不叫；分頁沒開時暫停，不自己開分頁）與定時（每 N 分鐘、可以先重新整理、分頁沒開時在背景開一下；`background: false` 則暫停）。`paused` 的盯哨什麼都不做（觀察者拿掉、排程跳過、晚到的回報不算），繼續時 `resync` 讓第一個值只記下。比較規則在 `triggered`／`comparable`（拿掉時間日期、忽略的字）。盯哨的資料用 `serial` 一次只改一件。小卡的「暫停盯哨」：`JobRouter.PauseWatch` 記下，擴充功能從 `/v1/web/commands` 的 `pause` 或 `/v1/watch` 回覆的 `{"pause":true}` 拿到後暫停；拿走之前這個盯哨的回報不算。「拿掉這份工作」只拿掉這一則，不停止來源（盯哨、流程的自動開始）；要停止來源的按鈕（`暫停盯哨`、`停用流程`）另外放。claude.ai、Claude Code 的工作是「先放下」（`JobBoard.Dismiss` → `Job.Dismissed`：不分給寵物、不叫、留在清單可以再打開，有新的「需要你／完成／失敗」才回來）：直接 `Remove` 的話分頁心跳是待命、不會再建立工作，使用者就沒地方打開了。看過的 claude.ai 回覆記在 `Job.SeenReply`（`ReplyPrint`／`SameReply`），同一則「完成」再來不叫。
  - 盯哨可以指定寵物（`pet` = 品種 id；`JobBoard.PetOf` 由 App 提供，指定的寵物有空時優先、不管牠有沒有勾自動接）與安靜（`quiet`：App 的 `SyncWork` 不讓寵物叫，只顯示對話框）。擴充功能從 `GET /v1/pets` 拿寵物清單。
  - `SignalServer` 只在 127.0.0.1 聽、檢查 Host 與 Origin；`JobRouter` 只把請求轉成回報，**絕不因為收到請求而執行任何指令**。
  - 被選到的寵物停下來等（`Pet.SetHeld` → `HeldBehavior`）：App 的 `UpdateHold` 每一格判斷滑鼠是不是停在牠或對話框上（`PetHost.HoverAt`，離開 0.6 秒內還算，對話框才點得到）、開著牠的右鍵選單、開著牠的工作的小卡。新的「使用者正在操作這隻寵物」的介面也算進去，不要讓寵物在使用者要點的時候走開。
  - 重複的回報（`JobBoard.DuplicateWindow` 內一模一樣的；claude.ai 的心跳不管隔多久）不會把看過的工作變回沒看過。小卡打開的工作從看過時重新算 `SignalKeep`。
  - 寵物的表現：`Pet.SetWork(state, seen)`（`Pet.Work.cs`）→ `WorkBehavior`／`CallBehavior`（`WorkBehaviors.cs`），工作中不睡覺。新的工作狀態表現也放這裡，並在 `PetWorkTests` 加測試；`petkit sim --job 0:working,8:needs-you,20:seen` 可以看。
  - 站到工作的視窗上：`Pet.SetWorkWindow(handle)` → `Pet.WorkPlace`；`Pet.Station`（住在資料夾裡 = 家，不然 = 工作的視窗）是寵物該待的視窗，`HomeBehavior`（名稱 `toWork`）爬過去、`AtStation()`；有 `Station` 時不自己跳下來、不爬別的視窗、不管活動範圍。工作結束（`Job.AtWork` 變 false）時 `Brain` 排 `hopDown`。新的「待在某個視窗」的邏輯用 `Station`，不要只看 `IsResident`。App 在 `PetApp.WorkWindows.cs`：工作的視窗（`Job.Window` 的根視窗；瀏覽器用擴充功能的 `place` → `WindowHint` 對出視窗）加進 `World.Windows`，掃描執行緒（`DesktopScanner.WorkWindows`）取樣被擋住的邊。`petkit sim --windows 2 --job … --job-window` 可以看，測試在 `WindowTests`。
  - 替你跑的指令：`CommandRunner.RunAsync(command, workDir, CommandOptions)`；指令照使用者寫的跑，DesktopPet 不判斷「有沒有風險」（腳本做什麼由使用者負責）；DesktopPet 只負責**自己不是注入的入口**：指令只來自使用者自己的設定與腳本資料夾，回報伺服器、擴充功能、匯入都不會讓指令被執行。輸出由 `OutputLines` 一行一行解碼（UTF-8，不是的話用系統主控台字碼頁）；`CommandRunner.ForFile` 把選的程式／腳本變成指令；`Executables.Hint` 在對話框提醒找不到的程式、商店捷徑、有視窗的程式。
  - 腳本跟寵物說話：輸出裡 `::pet` 開頭的行由 `PetMarkers.Parse` 解析、交給 `CommandOptions.OnMarker`，不算在輸出（小卡、雜湊、最後一行）裡；結束時仍照結束代碼決定完成或失敗。新的動詞加在 `PetMarkers`，並在 `JobTests` 加例子。
  - 停止指令（時間到、按停止）：`CommandOptions.Stop` 決定怎麼停；App 用 `ProcessTree.StopSparingWindows`，**不關有視窗的程式**和它們底下的行程（不能讓使用者沒存檔的東西不見）。`TimeoutMinutes` 0 = 不限（長期盯哨的腳本）。
- 流程（`Features/Flows/`，說明在 `docs/FLOWS.md`）：寵物只負責**觸發**與**照順序執行步驟、回報**，不內建寄信、資料庫、比對差異之類的業務邏輯（那是使用者自己的腳本與 API 的事；方便靠文件裡的例子，不靠模板）。
  - `FlowDefinition`（觸發 `FlowTrigger`、步驟 `FlowStep`）存在 `%APPDATA%\DesktopPet\flows.json`，`FlowState`（成功次數、上次時間、資料夾的基準）在 `%LOCALAPPDATA%`；`FlowStore` 讀寫、匯入（換掉重複的 id）、`Problems` 檢查設定。
  - 觸發的判斷都是純函式：`FlowSchedule.IsDue`、`FolderSignature.Compute`（檔名＋大小＋修改時間的雜湊）、`FolderChange.Decide`（通知安靜之後就算數、定時掃描要再確認一次、沒有基準而且有檔案 = 第一次整批）。App 的 `PetApp.Flows.cs` 只負責 `FileSystemWatcher`、計時、把結果交給 `JobBoard`（`JobKind.Flow`）。
  - `FlowRunner.RunAsync`：失敗就停（`Always` 的步驟照跑）、`::pet set` 傳值（內建的名稱不能蓋掉）、`::pet skip` 安靜結束；參數放進指令一律用 `FlowVars.ExpandCommand`（不是 `Expand`）：值是資料，引號外有 cmd 特殊符號時自動加引號，有雙引號、換行、會被 cmd 換掉的 `%名稱%` 時不執行那一步（算失敗、說明原因）。檔名、資料夾名稱、`::pet set` 的值都可能來自外面，**不能讓它們變成指令**；新的參數來源也走這裡，並在 `FlowTests` 加例子。新的內建參數加在 `FlowVars.BuiltIn` 與 `Start`，並在 `FlowTests` 加例子。
  - 匯入的流程一律先停用。
  - 流程集中在 flows.json，不屬於哪一隻寵物（`Pet` 只是偏好）；寵物選單「交給我做」用 `StartFlow(…, by: 這隻)` 指定。腳本資料夾（`ScriptLibrary`，設定 `jobs.scriptsFolder`）的腳本是不存檔的一步流程（`_scriptFlows`）。
  - API 步驟：`FlowStep.Http`（`HttpStep`；null = 指令步驟，給人看的一行用 `FlowStep.Describe()`）。`HttpTemplate.Build` 依位置把參數放進去（網址主機不能用參數、路徑查詢做網址編碼、標頭不能換行、JSON 依在不在引號裡跳脫或檢查是完整的值、沒有值的參數 = 不送出），`HttpRunner.RunAsync` 送出、判斷成功（2xx＋`Expect`）、再試、`JsonPick` 取值（取出的值進參數，和 `::pet set` 一樣）；`Curl.Parse`／`Format` 是貼上與複製。金鑰寫 `{secret:名稱}`，由 `FlowRunOptions.Secret` 提供（App 的 `Platform/SecretStore.cs`：DPAPI、`%LOCALAPPDATA%`，**不寫進 flows.json、不跟著匯出**）；用到的金鑰與 Token 在 `HttpCall.Secrets`，小卡、紀錄一律遮掉，名稱像金鑰的參數（`FlowVars.LooksSecret`）不顯示值。測試換掉 `FlowRunOptions.Send`；例子在 `HttpStepTests`。視窗是 `UI/HttpStepDialog.cs`、`UI/SecretsDialog.cs`。
  - 把檔案拖給寵物：`FlowTriggerKind.Files` 的流程（`Pattern` 篩選、`EachFile` 每個檔案各跑一次 = `FlowRunner.RunEachAsync`），參數 `{file}` `{files}` `{files_list}` `{count}`。
  - 什麼時候叫你在 `FlowNotify.End`（always／failed／changed：結果變了才叫，一直失敗時狀態不變）；`Background` 的流程跑的時候不送 Working。
  - 舊版 `pets[].command`（「幫我跑指令」）開啟時由 `MigrateCommands` 轉成流程。
  - 住在資料夾裡的寵物是那個資料夾的管家：`FlowFolders.IsAbout`（盯著它、或步驟在它裡面）的流程由 `KeeperOf` 交給牠；牠做的流程 `{folder}` = 牠的資料夾（`FlowVars.Start` 的 `home`）。家沒開著但在叫你（`WantsYou`）時 `UpdatePresence` 讓牠出來桌面上，看過之後 `Pet.LeaveForHome`（`LeaveForHomeBehavior`：開心一下、teleport_out）播完 `LeftForHome` 才藏起來。
- 保持電腦醒著：判斷是 Core 的 `Features/KeepAwake.cs`（`NeedsMachine`：哪些流程需要電腦醒著等它；`Decide`：模式、暫時保持、電池，純函式，測試在 `KeepAwakeTests`）；App 的 `PetApp.KeepAwake.cs` 每秒（工作計時器）算一次，有變才由 `Platform/PowerRequest.cs` 跟 Windows 要求（`PowerCreateRequest`，原因在 `powercfg /requests` 看得到；不能用時改用 UI 執行緒上的 `SetThreadExecutionState`），`Shutdown` 時收回。只擋閒置睡眠，不擋使用者或別的程式叫電腦睡；`PowerRequest.IgnoredBecause` 讀群組原則與電源計畫，Windows 會忽略要求時在選單上提醒。
- 系統匣的控制面板（左鍵點圖示；右鍵仍是原本的 `_trayMenu`）：
  - 外框是 WinForms 的 `UI/ControlPanel.cs`（彈出位置、失去焦點收起、釘住、拖動），內容是 `src/DesktopPet.App/Panel/` 的 HTML／CSS／JS，用 WebView2 顯示（建置時複製到輸出的 `panel\`；資料在 `%LOCALAPPDATA%\DesktopPet\WebView2`）。WebView2 的 SDK **內附在 `lib/WebView2`**（不是 NuGet 套件：使用者的電腦可能連不到 nuget.org），更新方法見那裡的 README；App 也不要加其他 NuGet 套件。WebView2 不能用時 `PanelFailed` 改開原本的選單。
  - 只顯示自己的網頁（虛擬主機 `panel.desktoppet.local`，其他導航、新視窗一律擋掉；CSP 只允許自己的檔案與 `data:` 圖片）。**工作的文字來自外面：JS 一律用 `textContent`，不要用 `innerHTML`。**
  - 訊息在 Core 的 `Features/Panel/PanelProtocol.cs`：面板 → App 只有 `Commands` 裡的要求（按了哪個按鈕），由 `PetApp.Panel.cs` 的 `DoPanelCommand` 決定做什麼；**網頁不能讓 App 執行指令**。App → 面板是 `PanelState()`（每秒、有變才送）。工作的按鈕直接用小卡的 `CardActions`，新的工作按鈕加在那裡就兩邊都有。測試在 `PanelTests`。
  - 改了面板的網頁，可以用 Playwright 打開 `Panel/index.html`、假裝 `window.chrome.webview` 送狀態進去截圖檢查（Linux 容器裡也可以）。
- 記憶體與「程式與連接埠」：判斷在 Core 的 `Features/Memory/`（純函式，測試在 `MemoryTests`）：`MemoryGroups` 依執行檔路徑合併行程、`MemoryAlert` 門檻／持續／冷卻（同一次很高裡的再提醒 `Repeat` 只顯示對話框）／95% 一次很高只叫一次／任何兩次之間至少 `MinGap`／`Mute`（降下來之前不叫）／降回門檻減 5% 重新計算、`EndPolicy` 能不能結束、`ProcessQuery` 搜尋與篩選（數字 = PID 或連接埠，`:5000`／`port:`、`pid:`）、`ProcessFamily` 子行程、`StableOrder` 清單順序。App：`Platform/ProcessMemory.cs`（私人工作集、擁有者、關鍵行程、視窗、命令列、強制結束）、`Platform/PortTable.cs`（`GetExtendedTcpTable`／`UdpTable`，和 `netstat -ano` 同一份資料）、`UI/ProcessWindow.cs`（視窗）、`PetApp.Memory.cs`（每秒排時間：總量每 5 秒；面板記憶體分頁開著時每 2 秒掃描；`JobKind.Memory` 叫你）。
  - 「程式與連接埠」是給**正常關不掉的程式**用的：選好按強制結束、確認一次就結束，不先「好好關」。**清單不能跳**：滑鼠在清單上、選了東西、右鍵選單開著、按了暫停時用 `StableOrder` 凍結順序（只更新數字、結束的變灰、新的接在最後）；改搜尋、篩選、排序時才重排。
  - **只能結束「你自己的、不是 Windows 本身」的程式**（同使用者同登入階段、不在 `EndPolicy.Protected`、不是關鍵行程、不是自己）；結束前比對開始時間，pid 被重複使用的不動；每次結束都寫進記錄檔。控制面板只能打開視窗（`processes`），**不能從面板或網頁結束任何程式**；不要加自動結束。
- 便利貼與提醒（說明在 `docs/NOTES.md`）：判斷在 Core 的 `Features/Notes/`（純函式，測試在 `NoteTests`）：`Note`／`NoteStore`（`%APPDATA%\DesktopPet\notes.json`）、`NoteSchedule`（`ShouldFire`／`MarkFired`：不重複的叫一次 = `Fired`，重複的叫了就把 `Due` 換成下一次，錯過幾次都只補叫一次；`Snooze`；`Next` 每天／平日／每週／每月）、`QuickTime.Parse`（從「明天下午 3 點」「30 分鐘後」「每天 9 點」抓時間，新的寫法加在這裡並在 `NoteTests` 加例子；抓錯時預覽看得到）。App 的 `PetApp.Notes.cs`：每秒 `NotesTick`，時間到交給 `JobBoard`（`JobKind.Reminder`，key `note:<id>`，`Pet` = 記下它的寵物品種），小卡按鈕在 `AddReminderActions`；桌面上的便利貼 `UI/StickyNote.cs` 和寵物在同一層（`KeepStickyDown`、`_petHandles`），按鈕的動作用 `_ui.Post` 等事件跑完再做（會關掉自己的視窗）；「記一下…」是 `UI/NoteDialogs.cs`，開著時那隻寵物停下來等（`_noteInputHost`）。面板的 `note*` 要求由 `DoNoteCommand` 處理，文字參數最多 `NoteStore.MaxText` 字（`PanelProtocol.TextCommands`）。
- 新的實用功能（搜尋…）：邏輯放 `DesktopPet.Core/Features/`（純 C#、寫單元測試），視窗與選單放 `DesktopPet.App`（`PetApp.Features.cs`、`UI/`）。寵物要對功能做反應時用 `Pet.React(...)`。
- 會動到使用者檔案的功能：**絕不刪除、不覆蓋**，先給預覽，執行後寫紀錄讓使用者可以復原。寵物本身不搬檔案：把檔案拖給寵物只是把路徑交給流程或腳本（`GiveFiles`）。唯一的例外是使用者自己打開的「整理檔案」視窗（2026-12 專案擁有者同意）：按了按鈕、確認之後才改名或移動。
- 整理檔案（全部重新命名、找出內容重複的檔案）：判斷都在 Core 的 `Features/Files/`（測試在 `FileToolsTests`，在暫存資料夾實際建檔）。
  - `FolderScan.List` 列檔案（跳過隱藏／系統檔、資料夾連結、「重複的檔案」資料夾、改名的暫時檔）；`FolderScan.Unsafe` 擋整個磁碟、系統與程式的資料夾、使用者資料夾本身（App 的 `PetApp.FileTools.cs` 給清單）。**新的會動檔案的功能也要先過這關。**
  - `RenamePlan.Build`：副檔名保留、新名稱跨子資料夾不重複、不和沒改名的東西撞名（加 `_2`；隨機的重抽）。`FileOps.Rename` 兩段式（先全部改成 `.dprn-…tmp` 再改成新名稱），`FileOps.Undo` 也是兩段式，所以連鎖改名可以復原。目標已經有東西時那一個不做。
  - `DuplicateFinder.Find`：大小 → 開頭 64 KB → 整個 SHA-256；`PlanMoves` 移到 `選的資料夾\重複的檔案\原本的子資料夾`，同名加「 (2)」；`Problem` 確保每組至少留一個。移動前再比一次大小與修改時間，被改過的不動。
  - 每次改名、移動都寫 `FileOpLog`（`%LOCALAPPDATA%\DesktopPet\file-logs\`，中途也存，當掉時復原找得回暫時檔）。
  - App：`UI/FileToolsWindow.cs`（兩個分頁、預覽：圖片直接讀、文字用 `FilePreview.ReadText`、其他用 `Platform/ShellThumbnail.cs` 的 Windows 縮圖）、`PetApp.FileTools.cs`（入口：系統匣、寵物選單、拖資料夾給寵物）。
- 建置與測試：

```bash
dotnet build DesktopPet.sln
```

```bash
dotnet test
```

## Windows 程式的限制

`src/DesktopPet.App` 只能在 Windows 執行（在 Linux 可以編譯，不能跑）。改到這部分時：

- 確認 `dotnet build DesktopPet.sln` 對 `net8.0-windows`（以及有 .NET 10 SDK 時的 `net10.0-windows`）都沒有錯誤與警告。
- 請使用者在 Windows 上執行，並打開 系統匣 →「開發者」→「顯示除錯圖層」後截圖：圖上會畫出平台（綠）、地板（藍）、圖示框線（黃；灰色虛線 = 被視窗擋住）、資料夾視窗（橘色虛線框；可以站的頂邊與可以爬的側邊是橘色粗線）以及每隻寵物目前的行為與動畫名稱；左上的文字會列出讀到的資料夾視窗與住在資料夾裡的寵物。
- 讀取資料夾視窗的程式在 `Platform/ExplorerWindows.cs`（Shell COM，在掃描執行緒上），每一格的位置更新、住在資料夾裡的寵物、拖進資料夾在 `PetApp.Windows.cs`。
- 記錄檔在 `%LOCALAPPDATA%\DesktopPet\desktoppet.log`。

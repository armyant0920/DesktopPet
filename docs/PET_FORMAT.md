# 寵物定義格式（pet.json）

每隻寵物是一個資料夾：`pets/<id>/pet.json`。資料夾名稱就是 id（只用小寫英數與底線）。
JSON 可以寫註解（`//`）和結尾逗號。加上 `"$schema": "../pet.schema.json"`，VS Code 等編輯器就會提示欄位與說明。
（寵物工作室和 `petkit set` 存檔時會重新排版，註解不會保留。）

改完一定要跑：

```bash
./petkit.sh validate <id>
```

錯誤訊息會附上 JSON 路徑（例如 `animations.walk.tracks.squashY[2][1]`），照著改就好。

---

## 1. 基本觀念

### 美術像素與座標

- 所有尺寸都是**美術像素**（art pixel）。顯示時整數倍放大（依使用者選的大小與螢幕 DPI，通常 3～6 倍）。
- 畫布（`canvas`）預設 48×48。`originX/originY` 是**腳底中心**在畫布上的位置；寵物在桌面上的位置就是腳底。
- Y 軸往下為正。動畫裡的 `hop`（離地高度）往上為正。
- **動畫一律以「面向右邊」撰寫**。寵物面向左邊時，系統會自動鏡射畫面以及 `lean`、`shiftX`、`lookX`。

### 繼承（extends）

```jsonc
{ "extends": "_slime", "name": "果凍", "palette": { "3": "#ff9ad5" } }
```

- 子定義會和父定義**深層合併**：物件逐欄位合併，子定義寫的欄位覆蓋父定義。
- **陣列整個取代**（不合併）。
- 值寫 `null` = 刪除父定義的那個欄位。
- 物件裡寫 `"$replace": true` = 不合併，整個換掉（例如完全重寫某段動畫：`"walk": { "$replace": true, "length": 1, ... }`）。
- `"abstract": true` 的定義是範本，不會出現在選單上（例如 `_slime`）。
- 載入順序：內建 `pets/` → `%APPDATA%\DesktopPet\pets` → `settings.json` 的 `extraPetFolders`。後面的同 id 會覆蓋前面的。

### 畫面是怎麼組成的（由後到前）

1. 影子
2. `layer: back` 的配件與特效
3. **身體**（程式生成：形狀 → 四階光影 → 外框 → 受光外框 → 邊緣光）
4. 身體裡的東西（`inner`）、花紋（`patterns`）、高光（`body.highlight`）
5. 臉：眼睛、嘴巴、腮紅
6. `layer: front` 的配件與特效

身體會依動畫壓扁、拉長、傾斜、果凍晃動；花紋、臉、配件都會跟著身體表面移動。

---

## 2. palette（調色盤）

```json
"palette": { "K": "#1b2447", "1": "#2c3f9c", "P": "#ff7fa8b0" }
```

- 一個字元對應一個顏色（`#rrggbb` 或含透明度的 `#rrggbbaa`）。`.` 和空白固定代表透明，不能定義。
- 範本 `_slime` 的慣例：

| 字元 | 用途 |
|---|---|
| `K` / `k` | 外框 / 受光面的外框 |
| `1` `2` `3` `4` | 身體由暗到亮四階 |
| `5` | 高光 |
| `W` `E` | 眼白反光、眼睛 |
| `M` `T` | 嘴巴內部、舌頭 |
| `P` | 腮紅（半透明） |

換顏色通常只要改 `K k 1 2 3 4 5` 七個字元。

### paletteCycle（調色盤循環）

復古遊戲常用的發光技巧：讓某個字元的顏色隨時間輪替。

```json
"paletteCycle": { "G": { "colors": ["#ff7a1a", "#ffb44a", "#ffe08a", "#ffb44a"], "period": 1.6, "smooth": true } }
```

---

## 3. stamps（像素圖）

手繪的小圖：一個字串是一列，一個字元是一格像素。

```json
"stamps": {
  "eye_open": { "rows": ["WE", "EE", "EE", "EE"], "pivot": [1, 2] },
  "dot": ["E"]
}
```

- `pivot`：錨點（預設是中心）。畫的時候錨點對齊目標位置，鏡射時以錨點為軸。
- 臉部元件的錨點慣例：眼睛 = 眼睛中心；嘴巴 = 上緣中心。

---

## 4. body（身體）

```json
"body": {
  "width": 26, "height": 20,
  "center": 0.4, "topPower": 2.1, "bottomPower": 2.8, "sag": 0.3, "peak": 0,
  "ramp": "1234", "outline": "K", "outlineLit": "k", "thresholds": [-0.1, 0.28, 0.62],
  "rimLight": true, "shadow": true,
  "highlight": { "stamp": "shine", "x": -0.45, "y": 0.74 },
  "jiggle": { "freq": 5, "damping": 0.18 },
  "sway": { "freq": 3, "damping": 0.25 },
  "skirt": { "amplitude": 1.2, "waves": 3, "speed": 1 }
}
```

| 欄位 | 說明 |
|---|---|
| `width` `height` | 身體大小（美術像素） |
| `center` | 最寬處在哪個高度（0 底 ～ 1 頂）。小 = 下盤大 |
| `topPower` / `bottomPower` | 上/下半部的方圓（2 = 橢圓；越大越方、越像麻糬） |
| `sag` | 下垂量：越大底部越平越寬 |
| `peak` | 頭頂尖角（0 = 圓頂；0.6～1 = 水滴型） |
| `ramp` | 四個調色盤字元，由暗到亮 |
| `thresholds` | 四階光影的分界，往左移 = 亮部變多 |
| `outlineLit` | 受光那一側的外框顏色（像素畫的 sel-out 技巧） |
| `rimLight` | 背光側邊緣補一道亮線 |
| `shadow` | `true`/`false` 或影子顏色 |
| `highlight` | 高光的 stamp 與位置（x：-1～1 半寬；y：0～1 身高） |
| `jiggle` | 上下果凍彈簧：`freq` 頻率（Hz）、`damping` 阻尼（小 = 晃很久） |
| `sway` | 左右慣性彈簧（急停、被拖著跑時會甩） |
| `skirt` | 底部波浪裙擺（幽靈型） |
| `alpha` | 整體透明度 |

---

## 5. face（臉）

```json
"face": {
  "y": 0.45, "eyeSpacing": 8, "mouthY": 4, "shift": 3,
  "defaultEyes": "open", "defaultMouth": "smile",
  "eyes": { "open": "eye_open", "closed": "eye_closed", "wink": ["eye_open", "eye_happy"] },
  "mouths": { "smile": "mouth_smile", "open": "mouth_open" },
  "blush": { "stamp": "blush", "dx": 3, "dy": 2, "always": false },
  "autoBlink": { "interval": [2.5, 6], "double": 0.2 }
}
```

- `y`：眼睛高度（身高比例）；`eyeSpacing`：兩眼距離；`mouthY`：嘴在眼睛下方幾格；`shift`：臉往面向方向偏幾格（產生立體感）。
- `eyes`：表情名稱 → stamp，或 `[左眼, 右眼]`。**必須有 `closed`**（自動眨眼用）。
- 範本已有的表情：`open half closed happy sleep wide focus squint dizzy`；嘴型：`smile open big o flat wavy cat yawn tongue small fang`。
- 眼睛和嘴巴的「樣式」：只要換掉平常的樣子，所有動畫就都跟著換，其他表情（開心、驚訝、睡覺）不變。
  範本裡有幾組現成的（寵物工作室「裝飾」分頁、`petkit deco <id> eyes=bean mouth=cat` 用的就是這些）：

  | 樣式 | `eyes.open` / `half` / `closed` |
  |---|---|
  | 圓圓眼（預設） | `eye_open` / `eye_half` / `eye_closed` |
  | 豆豆眼 | `eye_bean` / `eye_bean_half` / `eye_bean_half` |
  | 閃亮大眼 | `eye_big` / `eye_big_half` / `eye_big_closed` |
  | 細長眼 | `eye_tall` / `eye_tall_half` / `eye_tall_closed` |
  | 瞇瞇眼 | `eye_line`（三個都用它） |

  嘴巴改 `face.mouths.smile`：`mouth_smile`（微笑）、`mouth_small`（小嘴）、`mouth_cat`（貓嘴）、`mouth_fang`（虎牙）、
  `mouth_flat`、`mouth_wavy`、`mouth_tongue`、`mouth_none`（沒有嘴巴）。
- 眼睛會自動看向滑鼠（動畫有寫 `lookX`/`lookY` 時以動畫為準）。

---

## 6. 裝飾

裝飾可以在品種之間混搭：寵物工作室的「裝飾」分頁，或 `petkit deco`（見下面「混搭」）；也可以用像素編輯器或 `petkit draw` 自己畫（見下面「自己畫」）。
`inner`、`accessories` 的元素、`effects` 的特效都可以加 `"label": "閃電"`，混搭清單上就會顯示這個名字。

### patterns（花紋）

貼在身體表面、會跟著變形的小圖（熔熔的裂縫）：

```json
"patterns": [{ "stamp": "crack_a", "x": 0.42, "y": 0.84 }]
```

### inner（身體裡的東西）

```json
"inner": { "stamps": ["bubble_s", "bubble_m"], "count": 3, "motion": "rise", "speed": 5, "frameTime": 0.25 }
```

`motion`：`rise`（由下往上冒，泡泡）或 `twinkle`（原地閃爍，星星）。

### accessories（配件）

```json
"accessories": [{
  "id": "leaf", "anchor": "top", "offset": [0, 1], "layer": "front",
  "stamps": { "center": "leaf_c", "left": "leaf_l", "right": "leaf_r" },
  "spring": { "stiffness": 160, "damping": 10, "max": 3, "tilt": 0.6 }
}]
```

- `anchor`：`top`（頭頂）、`face`、`center`、`bottom`。
- `spring`：配件用彈簧延遲跟上身體（跳起來時葉子會慢半拍）；偏移超過 `tilt` 時自動換成 `left` / `right` 變體。
- `orbit`：`{ "rx": 14, "ry": 4, "speed": 0.3 }` 繞著身體轉，轉到後面時自動畫在身體後方。
- 動畫裡可以用 `acc.<id>` 通道指定變體（`center`、`left`、`right`、`hidden`、`auto` 或自訂名稱）。

### 混搭（從別的品種拿裝飾）

```bash
./petkit.sh deco                     # 列出所有品種可以混搭的裝飾
./petkit.sh deco berry               # 標出 berry 已經有哪些
./petkit.sh deco berry +spark.acc.bolt +magma.pattern inner=cosmo.inner eyes=big mouth=cat
./petkit.sh deco berry spark.acc.bolt.height=2 magma.ambient.ember.every=3 -frost.ambient.snow
```

加上去時會自動做這些事（程式在 `src/DesktopPet.Core/Editing/Decorations.cs`，工作室用同一套）：

- 用到的像素圖複製成 `<來源>_<名稱>`（例如 `spark_bolt_c`）；這隻寵物已經有一模一樣的就直接用。
- 顏色：外框與身體色階（`K k 1 2 3 4 5`）**不複製**，裝飾會配合新身體的顏色（例如閃電的外框變成新身體的外框色）。
  其他字元：這隻寵物有同樣顏色就共用；沒有就加上；同一個字元在這裡是別的顏色時，換一個沒用到的字元（顏色保持原樣）。
  有 `paletteCycle` 的顏色（熔熔發光的裂縫）會連同循環一起複製。
- 拿掉時，只有它用到、而且是這隻寵物自己加的像素圖、特效、顏色會一起清掉；繼承來的配件拿掉時，動畫裡的 `acc.<id>` 通道會寫成 `null`。
- 「有沒有這個裝飾」是比對像素圖的形狀（不看顏色和名稱），所以換了身體顏色也認得出來。

可以調的參數：身體裡的東西 `count`、`speed`（`twinkle` 的是 `frameTime`）；配件 `x`、`height`（越大越高），會繞圈的還有 `orbitWidth`、`orbitSpeed`；
特效 `every`（平均幾秒冒一次，保持原本最短：最長的比例）、`count`（一次冒幾個）。

### 自己畫（像素編輯器、`petkit draw`）

寵物工作室「裝飾」分頁的「自己畫…」按鈕會打開像素編輯器；`petkit draw` 是同一套邏輯
（`src/DesktopPet.Core/Editing/Drawings.cs`、`PixelArt.cs`），也可以改畫或拿掉寵物身上原本的東西。

```bash
./petkit.sh draw berry                                     # 列出可以改畫的東西（編號）
./petkit.sh draw berry acc ..H../.HhH./..K../..K.. --label 小花
./petkit.sh draw berry eyes .W./EEE/EEE                    # 只給睜開的一格：半閉、閉上自動產生
./petkit.sh draw berry fx ..Y../.YyY./..Y.. ..y.. --motion rise --every 3
./petkit.sh draw berry pattern a.a/.a./a.a --colors a=#ffd84a   # a 換成新增的顏色
./petkit.sh draw berry --edit 5 ..H../HHHHH/..K..          # 改畫第 5 個（也可以寫名字：--edit 小花）
./petkit.sh draw berry --edit 小花 --height 2               # 不給列 = 只改選項
./petkit.sh draw berry --remove 6                          # 拿掉第 6 個（眼睛、嘴巴 = 恢復原本的）
```

每個參數是一格，列之間用 `/` 分隔，`.` 是透明，其他字元是 `palette` 的顏色。

| 種類 | 畫成 | 對齊點（預設 `pivot`） | 說明 |
|---|---|---|---|
| `eyes` | `face.eyes` 的 `open` / `half` / `closed`（兩眼用同一張） | 中心 | 只畫睜開時：半閉 = 留下面一半；閉上 = 在最下面一列畫一條和眼睛一樣寬的線（和範本的眼睛同一種做法）。`--no-blink` 自己給三格 |
| `mouth` | `face.mouths.smile` | 上緣中間 | |
| `pattern` | 新增一個 `patterns` 元素 | 中心 | `--x` -1～1（左右）、`--y` 0～1（腳底到頭頂）；只畫在身體裡面，不會蓋到外框 |
| `inner` | 取代 `inner` | 中心 | `--motion rise`（每個隨機用一格）或 `twinkle`（各格來回播放）；最多 4 格 |
| `acc` | 新增一個配件 | 下緣中間（接在身上的那一點） | `--anchor`、`--x`、`--height`；傾斜用的 `left` / `right` 由中間那張斜切自動產生（`--no-tilt` 不要） |
| `fx` | 新增一個特效，並加進 `ambient` | 中心 | `--motion rise`（往上飄）、`fall`（飄落）、`twinkle`（原地閃一下）、`burst`（往外散開）；`--every` `--count`；最多 6 格 |

像素圖的名字與清理（工作室和 petkit 一樣）：

- 新畫的用 `my_` 開頭：`my_eye_open`、`my_mouth`、`my_pattern`、`my_inner`、`<配件 id>_c` / `_l` / `_r`、`<特效>_1`、`_2`…，名字已經有人用就加 `_2`。
- 畫得和這隻寵物已經有的某張一模一樣 → 直接用那張（例如畫出和 `eye_half` 一樣的半閉眼）。
- 改畫這隻寵物**自己的**、而且只有這裡用到的像素圖 → 原地改，名字不變；繼承來的或其他地方也用到的 → 另存新的一張，原本的不動（所以改畫繼承來的配件不會影響品種本身）。
- 沒改到的格子保持原本的名字；不再用到的、這隻寵物自己的像素圖和顏色會清掉。
- 新增的顏色從沒用到的字元裡挑，只有圖上真的用到時才寫進 `palette`。
- 新畫的配件、特效、身體裡的東西會加上 `label`，所以也會出現在混搭清單，其他寵物可以拿去用。

---

## 7. effects（特效粒子）與 ambient

```json
"effects": {
  "heart": { "frames": ["heart"], "life": 1.2, "anchor": "top", "offset": [0, -2], "vel": [0, -14], "sway": [3, 1.5] },
  "dust": { "frames": ["dust_1", "dust_2", "dust_3"], "life": 0.4, "anchor": "feet", "offset": [8, 0], "mirror": true, "world": true }
},
"ambient": [{ "fx": "bubble_pop", "every": [3, 8], "clips": ["idle"], "whileSleeping": false }]
```

| 欄位 | 說明 |
|---|---|
| `frames` / `frameTime` | 逐格圖；`frameTime` 0 = 平均分配在生命週期 |
| `life` | 存活秒數（可用 `[最小, 最大]`） |
| `anchor` | `top` `face` `center` `feet` |
| `offset` `spread` | 出生位置與隨機範圍（美術像素） |
| `vel` `velSpread` `gravity` | 速度（像素/秒，y 負 = 往上）與重力 |
| `sway` | `[幅度, 頻率]` 左右飄 |
| `count` | 一次生幾個 |
| `world` | `true` = 留在原地不跟著寵物（腳印、殘影） |
| `mirror` | 左右各生一個（落地灰塵） |
| `layer` | `back` = 畫在身體後面 |
| `blinkOut` | 快消失時閃爍（預設 true） |

`ambient` 會每隔 `every` 秒自動產生特效；`clips` 限定在哪些動畫播放時才產生。

---

## 8. movement（移動）

```json
"movement": { "mode": "hop", "speed": 40, "gravity": 620, "maxRise": 60, "superRise": 110, "maxJumpDistance": 90 }
```

| 欄位 | 說明 |
|---|---|
| `mode` | `hop` 一跳一跳走（速度由 walk 動畫的 `drive` 決定）、`slide` 滑行（有加減速）、`float` 漂浮 |
| `speed` `accel` | 速度（美術像素/秒）、加速度 |
| `gravity` | 重力 |
| `maxRise` | 一般跳躍最高能跳多高；`superRise` 蓄力大跳（0 = 不會） |
| `maxJumpDistance` | 最遠跳多遠 |
| `climbSpeed` | 爬資料夾視窗側邊的速度（0 或不寫 = `speed` × 0.7）；重的寵物爬得慢比較有「努力」的感覺 |
| `jumpClearance` | 跳躍弧線比較高的那端再高出多少 |
| `floatHeight` | 漂浮型離地高度範圍 |
| `bounciness` | 被丟出去撞牆時的反彈 |
| `weight` | 越重落地晃得越大 |

---

## 9. animations（動畫）

```json
"walk": {
  "length": 0.7, "loop": true, "fps": 0, "rate": 1,
  "tracks": {
    "squashY": [[0, 1], [0.1, 0.78, "out"], [0.25, 1.12, "out"], [0.55, 1, "sine"]],
    "hop":     [[0.1, 0], [0.3, 6, "out"], [0.5, 0, "in"]],
    "drive":   [[0, 0], [0.12, 1.4, "out"], [0.5, 0.2], [0.6, 0]],
    "eyes":    [[0, "open"], [0.5, "happy"]]
  },
  "events": [{ "t": 0.5, "fx": "dust", "jiggle": 0.25 }],
  "next": "idle"
}
```

- `length`（秒）、`loop`、`next`（非循環播完後接哪段）、`rate`（播放速度倍率）。
- `fps`：> 0 時取樣時間會量化成這個影格率（8～15 = 手繪動畫的「格數感」；位置移動仍然是 60 FPS 平滑）。
- 關鍵影格：`[時間, 值, "緩動"]`。緩動作用在**上一格 → 這一格**：`linear`、`step`、`in`、`out`、`inout`、`sine`、`back`（超過再回來）。
- `events`：在某時間點產生特效（`fx`）、果凍衝量（`jiggle`，正 = 被壓扁）、左右衝量（`sway`）。

### 通道

| 通道 | 說明 |
|---|---|
| `squashX` `squashY` | 縮放（1 = 原本；壓扁時 X 變大、Y 變小，體積感才對） |
| `lean` | 上半身往前傾（像素） |
| `hop` | 離地高度（像素） |
| `shiftX` | 整個左右平移（像素，抖動用 `step`） |
| `wobble` `wobbleSpeed` | 表面波動 |
| `alpha` `dissolve` | 透明度、像素溶解（瞬間移動用） |
| `lookX` `lookY` | 眼睛方向（-1/0/1） |
| `faceY` | 臉的高度偏移 |
| `drive` | hop 型走路時「這一刻往前走多快」：跳在空中時大、落地時 0 |
| `eyes` `mouth` `blush` | 表情（離散值） |
| `acc.<id>` | 配件變體 |

### 引擎會播放的動畫

必要（缺了會報錯）：`idle walk jump_prep jump_up jump_fall land fall drag sleep`

| 動畫 | 什麼時候 |
|---|---|
| `idle` | 沒事做 |
| `walk` | 走路 |
| `turn` | 轉身（hop 型） |
| `jump_prep` → `jump_up` → `jump_fall` → `land` | 跳躍；`jump_charge` = 蓄力大跳的準備 |
| `fall` | 被丟出去、從邊緣掉下來 |
| `drag` | 被滑鼠抓著 |
| `sleep_start` → `sleep` → `wake` | 睡覺 |
| `happy` | 被點、玩得開心 |
| `surprised` | 被叫醒、被放下 |
| `dizzy` | 被連點 |
| `petted` | 被摸摸（持續到滑鼠離開） |
| `teleport_out` → `teleport_in` | 瞬間移動 |
| `dash_prep` → `dash` → `dash_stop` | 衝刺 |
| `climb` | 抓著資料夾視窗的側邊往上爬（循環；`drive` 大 = 這一刻往上移動快，做出一蹬一蹬的感覺） |
| `hang` | 掛在視窗邊上：爬到一半滑下來、在頂邊探出去太多時（循環，冒汗） |
| `pull_up` | 爬到頂邊、翻上去 |
| `edge_peek` | 走到視窗頂邊的邊緣往下看 |
| `edge_panic` | 發現太邊緣了、驚慌（之後可能掉下去，落地後 `dizzy`） |
| `nibble` | 啃視窗邊緣（循環；`crumbs` 特效掉碎屑） |
| `work` | 替你做的工作進行中：專心低頭（循環；`busy` 特效冒「…」）。見 [JOBS.md](JOBS.md) |
| `call` | 工作需要你（要核准、時間到…）：跳起來揮手（循環；冒「！」） |
| 其他名稱 | 可以在 `brain.idle.variants` 或 `brain.emote.clips` 引用 |

範本 `_slime` 已經有上面所有的動畫；品種只需要覆寫想要不一樣的部分（例如熔熔爬得特別吃力）。

---

## 10. brain（行為）

每個行為有 `weight`（越大越常做）和自己的參數。寵物做完一件事後依權重隨機挑下一件。

```json
"brain": {
  "idle": { "weight": 5, "duration": [2, 6], "variants": { "idle_bounce": 2, "idle_look": 1 }, "variantChance": 0.5 },
  "wander": { "weight": 5, "distance": [40, 160], "speed": 1, "dropChance": 0.25, "jumpOnBump": 0.6 },
  "sleep": { "weight": 0.6, "duration": [15, 40], "minAwake": 45 }
}
```

| 行為 | 參數 |
|---|---|
| `idle` | `duration` 秒、`variants`（穿插的小動作與權重）、`variantChance` |
| `wander` | `distance`、`speed`（倍率）、`dropChance`（站在圖示上時，直接走出邊緣掉下去的機率）、`jumpOnBump`（走路撞到圖示時跳上去的機率） |
| `climb` | 跳到附近的圖示上；`maxWalk` 最遠走多遠去找 |
| `hopDown` | 從圖示（或資料夾視窗）上跳下來；太高時沿著視窗側邊爬下來 |
| `climbWindow` | 走到資料夾視窗旁邊、跳上側邊、爬上去、翻上頂邊；`maxWalk` 最遠走多遠去找（爬不到頂時爬一段、看看風景再爬下來） |
| `peekEdge` | 在視窗頂邊走到邊緣往下看：有時退回來、有時掛在邊上爬回去、有時驚慌地掉下去 |
| `nibble` | 站在視窗頂邊啃一啃 |
| `sleep` | `duration`、`minAwake`（醒著多久之後才會想睡） |
| `followCursor` | 追滑鼠一小段：`range`、`duration`、`speed` |
| `teleport` | 瞬間移動：`iconChance`（落在圖示上的機率） |
| `dash` | 衝刺：`distance`、`speed` |
| `emote` | 播一段動作：`clips` `{ 動畫: 權重 }` |
| `bump` | **不是行為，是設定**（不會被隨機挑到，`weight` 沒有作用）：走路撞到別的寵物時的反應，見下面 |

### 撞到別的寵物（`bump`）

```json
"bump": { "chance": 0.6, "cooldown": 15, "reactions": { "greet": 2, "hopOver": 1.5, "bonk": 1 } }
```

| 欄位 | 說明 |
|---|---|
| `chance` | 走路撞到站著的寵物時停下來反應的機會（0～1）；其他時候擦身而過。0 = 從來不撞 |
| `cooldown` | 同一對寵物撞過之後幾秒內可以互相穿過（沒反應時是 6 秒） |
| `reactions.greet` | 打招呼：冒愛心、開心一下，退一步再轉頭看對方；對方會回應（音符、開心）。對方在睡覺的話小聲地轉身離開 |
| `reactions.hopOver` | 從對方頭上跳過去：需要的高度（對方身高 × 1.15 + 6）超過 `maxRise` 和 `superRise` 就不會選；對面沒地方站（平台邊緣、活動範圍外、打字的地方、又有別隻）也不會選 |
| `reactions.bonk` | 撞個正著：冒汗、嚇一跳往後退，對方也嚇一跳。**衝刺**（速度倍率 ≥ 2.5）撞上去一定是這個，還會頭暈 |

只有走路會撞到；讓路、回家、回活動範圍、被摸這些「重要的事」不會停下來。漂浮型不會撞。範本的設定在 `_slime`，各品種只寫不同的地方（例如 `spark` 的 `hopOver` 比重高、`magma` 是 0）。
另外有幾個不用設定、引擎自動做的行為：
- 抓著牆卻沒事做時會翻上去或爬下來（`holdOn`）。
- 住在資料夾裡的寵物離家太遠時會走回去、爬上去，爬不上去就瞬間移動回家（`home`）。
- 擋到使用者正在打字的地方時，打斷手上的事、快步走（飄）到旁邊，轉頭看著使用者打字（`makeWay`）；走過去超過 5 秒就用瞬間移動。
- 在活動範圍外面時走回去，走不到就瞬間移動（`backToArea`）。
- 停下來和別的寵物疊在一起時（發呆時超過一秒、或做完一件事時）挪到旁邊不擠的地方，轉頭看看對方（`makeRoom`）；附近都擠滿了就等一下再說。
- 走路撞到別的寵物時的反應（`bump(greet)`、`bump(hopOver)`、`bump(bonk)`），被撞的那隻 `greeted`、`bumped`；被跳下來的壓到 `squashed`。
- 被丟出去的寵物飛過別的寵物：從旁邊撞到就把牠撞飛（兩隻都播 `fall`，落地太用力會頭暈）；從上面掉在頭上就彈到旁邊，下面那隻被壓扁一下。
所有行為挑目標時都會避開打字的地方、留在活動範圍裡，物理層也會擋住（走路、漂浮時不會從外面進去），所以寫新行為時不用特別處理；需要的話可以用 `pet.SafeWalkTarget(x)`、`pet.SafeFloatTarget(p)`、`pet.InArea(x)`、`pet.WouldBeInTheWay(x, y)`。要停在別的寵物旁邊而不是身上，用 `pet.UncrowdedWalkTarget(x)`；檢查某個位置擠不擠用 `pet.CrowdedBy(x)`。

要停用父定義的某個行為：`"teleport": null`。整個重寫：`"brain": { "$replace": true, ... }`。

新的行為要寫 C#：繼承 `Behavior`、實作 `Run()`（用 `yield return` 一步一步做），再到 `BehaviorRegistry` 註冊名稱。見 `src/DesktopPet.Core/Simulation/Behaviors.cs`。

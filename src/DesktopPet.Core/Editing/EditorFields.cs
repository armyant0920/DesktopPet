namespace DesktopPet.Core.Editing;

public enum FieldKind { Text, Number, Integer, Color, Choice, Bool }

/// <summary>工作室右邊可以調的一個欄位。<see cref="Path"/> 是 pet.json 裡的路徑（見 docs/PET_FORMAT.md）。</summary>
public sealed record Field(
    string Label, string Path, FieldKind Kind,
    double Min = 0, double Max = 1, double Fallback = 0, string Help = "",
    (string Value, string Label)[]? Choices = null)
{
    /// <summary>調色盤欄位對應的字元（palette.K → 'K'）。</summary>
    public char ColorKey => Path.StartsWith("palette.", StringComparison.Ordinal) ? Path[^1] : '\0';
}

/// <param name="Actions">區塊標題下方的按鈕：（動作代號, 文字, 說明）。</param>
public sealed record Section(string Title, Field[] Fields, string? Note = null, (string Id, string Text, string Help)[]? Actions = null);

/// <summary>
/// 寵物工作室（Windows 程式）右邊提供的欄位。只放「改了一定看得出差別、又不容易改壞」的參數；
/// 其他進階內容（像素圖、動畫關鍵影格、特效）在「JSON」分頁直接編輯。
/// </summary>
public static class EditorFields
{
    public const string ActionAutoPalette = "auto-palette";
    public const string ActionRandomPalette = "random-palette";

    public static readonly Section[] All =
    {
        new("基本資料", new Field[]
        {
            new("名稱", "name", FieldKind.Text, Help: "顯示在選單上的名字。"),
            new("說明", "description", FieldKind.Text, Help: "一句話介紹這隻寵物（滑鼠停在選單上時顯示）。"),
        }),

        new("顏色", new Field[]
        {
            new("主色（身體）", "palette.3", FieldKind.Color, Help: "身體中間偏亮的顏色。按上面的「一鍵配色」會依它算出其他顏色。"),
            new("亮部", "palette.4", FieldKind.Color, Help: "受光的一面（光源在左上方）。"),
            new("高光", "palette.5", FieldKind.Color, Help: "最亮的反光點。"),
            new("暗部", "palette.2", FieldKind.Color, Help: "背光的一面。"),
            new("最暗", "palette.1", FieldKind.Color, Help: "最暗的地方（底部、右下）。"),
            new("外框", "palette.K", FieldKind.Color, Help: "比「最暗」更暗、帶一點色相的顏色，不要用純黑。"),
            new("受光外框", "palette.k", FieldKind.Color, Help: "左上方受光那一側的外框，比外框亮一點（像素畫的 sel-out 技巧）。"),
            new("眼睛", "palette.E", FieldKind.Color, Help: "眼睛和身體的明暗差要夠大，臉才看得清楚。"),
            new("嘴巴", "palette.M", FieldKind.Color),
            new("腮紅", "palette.P", FieldKind.Color, Help: "半透明的腮紅（會保留原本的透明度）。"),
        },
        Note: "先選主色再按「一鍵配色」最快；之後可以再個別微調。",
        Actions: new[]
        {
            (ActionAutoPalette, "一鍵配色…", "選一個主色，自動產生外框、光影、高光，並讓眼睛和身體有足夠的對比。"),
            (ActionRandomPalette, "隨機配色", "隨機挑一個好看的主色並自動配色。"),
        }),

        new("身體形狀", new Field[]
        {
            new("寬度", "body.width", FieldKind.Integer, 12, 40, 24, "身體寬幾個像素。"),
            new("高度", "body.height", FieldKind.Integer, 10, 34, 19, "身體高幾個像素。"),
            new("最寬處", "body.center", FieldKind.Number, 0.1, 0.9, 0.4, "最寬的地方在哪個高度：小 = 下盤大，大 = 頭大。"),
            new("頭頂尖角", "body.peak", FieldKind.Number, 0, 1, 0, "0 = 圓頂；0.6～1 = 水滴型。"),
            new("底部下垂", "body.sag", FieldKind.Number, 0, 1, 0.3, "越大底部越平、越寬，像攤在地上。"),
            new("上半部方圓", "body.topPower", FieldKind.Number, 1.2, 5, 2.1, "2 = 橢圓；越大越方，像麻糬。"),
            new("下半部方圓", "body.bottomPower", FieldKind.Number, 1.2, 6, 3, "2 = 橢圓；越大越方。"),
            new("裙擺波浪", "body.skirt.amplitude", FieldKind.Number, 0, 3, 0, "幽靈型的波浪底部，0 = 沒有。"),
            new("透明度", "body.alpha", FieldKind.Number, 0.3, 1, 1, "1 = 不透明。"),
        },
        Note: "剪影要有辨識度：多試試形狀，而不只是換顏色。"),

        new("果凍感", new Field[]
        {
            new("上下彈跳頻率", "body.jiggle.freq", FieldKind.Number, 1, 10, 5, "落地、被戳時上下晃動的快慢（Hz）。越大越緊實。"),
            new("上下彈跳阻尼", "body.jiggle.damping", FieldKind.Number, 0.03, 0.6, 0.18, "越小晃越久（重、軟的寵物用小一點）。"),
            new("左右甩動頻率", "body.sway.freq", FieldKind.Number, 1, 8, 3, "急停、被拖著跑時左右甩的快慢。"),
            new("左右甩動阻尼", "body.sway.damping", FieldKind.Number, 0.05, 0.8, 0.25, "越小甩越久。"),
        }),

        new("臉", new Field[]
        {
            new("眼睛高度", "face.y", FieldKind.Number, 0.2, 0.8, 0.45, "眼睛在身高的哪個位置（0 = 底，1 = 頂）。"),
            new("兩眼距離", "face.eyeSpacing", FieldKind.Integer, 3, 16, 8, "兩眼中心相距幾個像素。"),
            new("嘴巴位置", "face.mouthY", FieldKind.Integer, 2, 8, 4, "嘴巴在眼睛下方幾個像素。"),
            new("臉偏向前方", "face.shift", FieldKind.Integer, 0, 6, 3, "臉往面向的方向偏幾格，看起來比較立體。"),
            new("一直有腮紅", "face.blush.always", FieldKind.Bool, Help: "平常就顯示腮紅（否則只有開心、被摸時才有）。"),
        }),

        new("移動", new Field[]
        {
            new("移動方式", "movement.mode", FieldKind.Choice, Help: "一跳一跳：走路的速度由動畫決定。滑行：在地上溜。漂浮：在空中飄（像飄飄）。",
                Choices: new[] { ("hop", "一跳一跳"), ("slide", "滑行"), ("float", "漂浮") }),
            new("速度", "movement.speed", FieldKind.Number, 8, 120, 28, "每秒走幾個像素。"),
            new("走路動畫速度", "animations.walk.rate", FieldKind.Number, 0.4, 2, 1, "走路動畫播放的快慢（1 = 原本）。"),
            new("跳躍高度", "movement.maxRise", FieldKind.Integer, 0, 140, 60, "一般跳躍最高能跳多高（像素）。"),
            new("蓄力大跳高度", "movement.superRise", FieldKind.Integer, 0, 220, 110, "蹲下蓄力後能跳多高；0 = 不會大跳。"),
            new("最遠跳躍距離", "movement.maxJumpDistance", FieldKind.Integer, 20, 220, 90, "一次最遠能跳多遠（像素）。"),
            new("重量", "movement.weight", FieldKind.Number, 0.3, 3, 1, "越重，落地晃得越大。"),
        }),

        new("個性", new Field[]
        {
            new("發呆", "brain.idle.weight", FieldKind.Number, 0, 10, 5, "做完一件事後，選「原地發呆」的機會。"),
            new("散步", "brain.wander.weight", FieldKind.Number, 0, 10, 5, "選「到處走走」的機會。"),
            new("爬上圖示", "brain.climb.weight", FieldKind.Number, 0, 10, 2, "跳到附近桌面圖示上的機會。"),
            new("從圖示跳下", "brain.hopDown.weight", FieldKind.Number, 0, 10, 1.5, "站在圖示上時，跳下來的機會。"),
            new("追滑鼠", "brain.followCursor.weight", FieldKind.Number, 0, 10, 1.5, "滑鼠在附近時跟過去的機會。"),
            new("睡覺", "brain.sleep.weight", FieldKind.Number, 0, 5, 0.6, "想睡覺的機會（醒著夠久之後才會睡）。"),
            new("最短睡多久（秒）", "brain.sleep.duration[0]", FieldKind.Integer, 5, 300, 15),
            new("最長睡多久（秒）", "brain.sleep.duration[1]", FieldKind.Integer, 5, 600, 45),
            new("醒著多久才想睡（秒）", "brain.sleep.minAwake", FieldKind.Integer, 10, 900, 90),
            new("撞到別的寵物時有反應", "brain.bump.chance", FieldKind.Number, 0, 1, 0.6, "走路撞到別的寵物時停下來反應的機會（0～1）；其他時候擦身而過。0 = 從來不撞。"),
            new("　打招呼", "brain.bump.reactions.greet", FieldKind.Number, 0, 5, 2, "撞到時：冒愛心、開心一下再退開。"),
            new("　跳過去", "brain.bump.reactions.hopOver", FieldKind.Number, 0, 5, 1.5, "撞到時：從對方頭上跳過去（跳不夠高就改成撞個正著）。"),
            new("　撞個正著", "brain.bump.reactions.bonk", FieldKind.Number, 0, 5, 1, "撞到時：嚇一跳往後退（衝刺撞上去一定是這個）。"),
        },
        Note: "數字是「機會的比重」：做完一件事後，依比重隨機挑下一件。0 = 不做。"),
    };
}

using System.Text.Json.Nodes;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Editing;

/// <summary>自己畫的東西是哪一種。</summary>
public enum DrawKind
{
    /// <summary>平常的眼睛（睜開、半閉、閉上）。</summary>
    Eyes,
    /// <summary>平常的嘴巴（表情 smile）。</summary>
    Mouth,
    /// <summary>身上的一個花紋。</summary>
    Pattern,
    /// <summary>身體裡的東西（一隻寵物只能有一種）。</summary>
    Inner,
    /// <summary>配件。</summary>
    Accessory,
    /// <summary>平常會自己冒出來的特效。</summary>
    Effect,
}

/// <summary>這隻寵物身上可以改畫的一樣東西（工作室「改畫」清單的一行）。</summary>
/// <param name="Index">花紋：patterns 陣列的位置。</param>
/// <param name="Key">配件：id；特效：effects 的名稱。</param>
public sealed record DrawingTarget(DrawKind Kind, string Label, int Index = -1, string? Key = null);

/// <summary>調色盤的一格（像素編輯器下面的顏色）。</summary>
/// <param name="Group">身體、臉、其他、新顏色。</param>
public sealed record PaletteSwatch(char Key, uint Color, string Group, string Hint);

/// <summary>特效的動作（套用時寫進 effects 的 life、vel、gravity…）。</summary>
public sealed record EffectMotion(string Id, string Label, JsonObject Params);

/// <summary>一個影格（眼睛的睜開／半閉／閉上、特效的第 n 格…）。</summary>
public sealed class DrawingFrame
{
    internal DrawingFrame(string label, PixelArt art)
    {
        Label = label;
        Art = art;
    }

    public string Label { get; internal set; }
    public PixelArt Art { get; set; }
    /// <summary>由別的影格自動產生（例如自動眨眼的半閉、閉上），不能直接畫。</summary>
    public bool Derived { get; internal set; }

    /// <summary>原本用的 stamp 名稱。</summary>
    internal string? Original;
    /// <summary>原本的 stamp 內容（沒改的時候原封不動寫回去）。</summary>
    internal JsonNode? OriginalNode;
    /// <summary>剛讀進來時的樣子。</summary>
    internal PixelArt? Loaded;
    /// <summary>原本的 stamp 是這隻寵物自己的、而且只有這裡用到：直接改它，名稱不變。</summary>
    internal bool Reusable;
    /// <summary>這次編輯新增的 stamp 名稱。</summary>
    internal string? Created;

    internal DrawingFrame Clone() => new(Label, Art.Clone())
    {
        Derived = Derived,
        Original = Original,
        OriginalNode = OriginalNode,
        Loaded = Loaded,
        Reusable = Reusable,
        Created = Created,
    };
}

/// <summary>復原用的一份影格快照。</summary>
public sealed class DrawingState
{
    internal DrawingState(List<DrawingFrame> frames) => Frames = frames;
    internal List<DrawingFrame> Frames { get; }
}

/// <summary>
/// 一次「自己畫」的編輯：畫眼睛、嘴巴、花紋、身體裡的東西、配件或特效。
/// 像素編輯器改 <see cref="Frames"/> 和位置等設定，每次改完呼叫 <see cref="Apply"/> 寫進寵物（可以一直重複呼叫，
/// 預覽就會即時更新）；取消時用 <see cref="PetDraft.Rollback"/> 回到開始前。
/// 新的像素圖叫 my_…；原本的像素圖如果是這隻寵物自己的、而且只有這裡用到，就直接改它；
/// 繼承來的（範本的眼睛、品種的配件）不會被改到，而是改用新畫的。
/// </summary>
public sealed class Drawing
{
    public static readonly EffectMotion[] EffectMotions =
    {
        new("rise", "往上飄", new JsonObject
        {
            ["life"] = new JsonArray(1.0, 1.4), ["anchor"] = "top", ["offset"] = new JsonArray(0, 3),
            ["spread"] = new JsonArray(9, 1), ["vel"] = new JsonArray(0, 12), ["velSpread"] = new JsonArray(3, 3),
            ["sway"] = new JsonArray(1.5, 1.3), ["world"] = true,
        }),
        new("fall", "飄落", new JsonObject
        {
            ["life"] = new JsonArray(1.2, 1.8), ["anchor"] = "top", ["offset"] = new JsonArray(0, 8),
            ["spread"] = new JsonArray(14, 2), ["vel"] = new JsonArray(0, -4), ["gravity"] = 6,
            ["sway"] = new JsonArray(2, 0.8), ["world"] = true,
        }),
        new("twinkle", "原地閃一下", new JsonObject
        {
            ["life"] = 0.6, ["anchor"] = "center", ["spread"] = new JsonArray(13, 9),
        }),
        new("burst", "往外散開", new JsonObject
        {
            ["life"] = 0.8, ["anchor"] = "center", ["spread"] = new JsonArray(3, 3),
            ["vel"] = new JsonArray(0, 6), ["velSpread"] = new JsonArray(16, 12), ["world"] = true,
        }),
    };

    /// <summary>保留原本的動作（改畫別的品種的特效時）。</summary>
    public const string KeepMotion = "keep";

    /// <summary>特效動作會寫的欄位：換動作時先全部清掉再寫新的。</summary>
    private static readonly string[] MotionKeys =
    {
        "frameTime", "life", "anchor", "offset", "spread", "vel", "velSpread", "gravity", "sway",
        "world", "layer", "blinkOut", "followFacing", "mirror",
    };

    public static readonly (string Id, string Label)[] InnerMotions = { ("rise", "往上冒"), ("twinkle", "原地閃爍") };
    public static readonly (string Id, string Label)[] Anchors = { ("top", "頭上"), ("face", "臉上"), ("center", "身體中間"), ("bottom", "腳邊") };

    private static readonly JsonObject DefaultSpring = new() { ["stiffness"] = 200, ["damping"] = 9, ["max"] = 3, ["tilt"] = 0.5 };

    private readonly Dictionary<char, uint> _newColors = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly DrawingFrame _tiltLeft = new("左傾", new PixelArt(1, 1)) { Derived = true };
    private readonly DrawingFrame _tiltRight = new("右傾", new PixelArt(1, 1)) { Derived = true };
    private int _patternIndex = -1;
    private string? _id;
    /// <summary>配件原本手繪的左右傾斜（沒改配件本身時保留）。</summary>
    private (string Left, string Right)? _origTilt;
    /// <summary>特效原本的動作（選回「保持原本的動作」時寫回去）。</summary>
    private JsonObject? _originalMotion;
    /// <summary>打開時的名稱（沒改就不寫）。</summary>
    private string _labelAtOpen = "";

    private Drawing(DrawKind kind, bool isNew)
    {
        Kind = kind;
        IsNew = isNew;
    }

    public DrawKind Kind { get; }
    /// <summary>新畫的（還不在寵物身上，第一次 <see cref="Apply"/> 才加上去）。</summary>
    public bool IsNew { get; }
    public List<DrawingFrame> Frames { get; } = new();
    /// <summary>名稱（身體裡的東西、配件、特效；會出現在其他寵物的裝飾清單）。</summary>
    public string Label { get; set; } = "";
    public bool HasLabel => Kind is DrawKind.Inner or DrawKind.Accessory or DrawKind.Effect;

    /// <summary>眼睛：半閉、閉上由睜開的樣子自動產生。</summary>
    public bool AutoBlink { get; set; }
    /// <summary>配件：自動產生「隨慣性傾斜」的左右兩張。</summary>
    public bool AutoTilt { get; set; }
    /// <summary>花紋：左右位置（-1～1，半個身寬）；配件：左右位置（像素，面向右邊時往右是正數）。</summary>
    public double X { get; set; }
    /// <summary>花紋：高度（0 = 腳、1 = 頭頂）；配件：高低（像素，越大越高）。</summary>
    public double Y { get; set; }
    /// <summary>配件：接在哪裡（top / face / center / bottom）。</summary>
    public string Anchor { get; set; } = "top";
    /// <summary>特效：<see cref="EffectMotions"/> 的 id 或 <see cref="KeepMotion"/>；身體裡的東西：rise / twinkle。</summary>
    public string Motion { get; set; } = "rise";
    /// <summary>特效：平均幾秒冒一次。</summary>
    public double Every { get; set; } = 3;
    /// <summary>特效：一次冒幾個；身體裡的東西：同時有幾個。</summary>
    public int Count { get; set; } = 1;
    /// <summary>特效的名稱（effects 的 key，套用後才確定）。</summary>
    public string? EffectName => Kind == DrawKind.Effect ? _id : null;

    /// <summary>影格數可以增減（特效、身體裡的東西）。</summary>
    public bool CanAddFrames => Kind is DrawKind.Effect or DrawKind.Inner;
    public int MaxFrames => Kind switch { DrawKind.Effect => 6, DrawKind.Inner => 4, _ => Frames.Count };

    public string Title => Kind switch
    {
        DrawKind.Eyes => "眼睛",
        DrawKind.Mouth => "嘴巴",
        DrawKind.Pattern => "花紋",
        DrawKind.Inner => "身體裡的東西",
        DrawKind.Accessory => "配件",
        _ => "特效",
    };

    /// <summary>畫布上那個「對齊點」代表什麼。</summary>
    public string ReferenceHint => Kind switch
    {
        DrawKind.Eyes => "十字是眼睛的中心。只要畫一隻，兩邊都會用同一張（光從左上方來，亮點畫在左上）。",
        DrawKind.Mouth => "十字是嘴巴的位置：嘴巴從這一列往下畫。",
        DrawKind.Pattern => "十字是花紋的中心；花紋只會畫在身體裡面，不會蓋到外框。",
        DrawKind.Inner => "十字是中心；會在身體裡飄來飄去。",
        DrawKind.Accessory => "十字是接在身上的點：配件從這裡往上長。",
        _ => "十字是中心。",
    };

    public int CanvasWidth => Frames[0].Art.Width;
    public int CanvasHeight => Frames[0].Art.Height;

    /// <summary>全部都是空的（新畫的東西按確定時可以不加）。</summary>
    public bool IsBlank => Frames.Where(f => !f.Derived).All(f => f.Art.IsEmpty);

    // ───────── 開始 ─────────

    /// <summary>畫新的。眼睛、嘴巴會從目前的樣子開始改。</summary>
    public static Drawing New(PetDraft d, DrawKind kind)
    {
        var eff = d.Effective;
        switch (kind)
        {
            case DrawKind.Eyes:
            case DrawKind.Mouth:
                return Open(d, new DrawingTarget(kind, ""));
            case DrawKind.Pattern:
            {
                var dr = new Drawing(kind, true) { X = 0.4, Y = 0.3 };
                dr.AddBlank("花紋", 11, 11);
                return dr;
            }
            case DrawKind.Inner:
            {
                var dr = new Drawing(kind, true) { Label = "我畫的小東西", Motion = "rise", Count = 3 };
                dr.AddBlank("樣子 1", 7, 7);
                // 一隻寵物只能有一種：原本的會被取代，用完的像素圖要清掉
                if (eff["inner"] is JsonObject old)
                    foreach (var s in DecoJson.Array(old, "stamps").Select(DecoJson.Str).OfType<string>()) dr._seen.Add(s);
                return dr;
            }
            case DrawKind.Accessory:
            {
                var ids = DecoJson.Array(eff, "accessories").OfType<JsonObject>().Select(a => DecoJson.Str(a["id"]) ?? "").ToHashSet();
                var dr = new Drawing(kind, true) { Label = "我畫的配件", Anchor = "top", Y = -1, AutoTilt = true };
                dr._id = DecoJson.Unique("my_acc", ids.Contains);
                dr.AddBlank("配件", 15, 13);
                return dr;
            }
            default:
            {
                var effects = eff["effects"] as JsonObject ?? new JsonObject();
                var dr = new Drawing(kind, true) { Label = "我畫的特效", Motion = "rise", Every = 3, Count = 1 };
                dr._id = DecoJson.Unique("my_fx", effects.ContainsKey);
                dr.AddBlank("第 1 格", 9, 9);
                return dr;
            }
        }
    }

    private void AddBlank(string label, int w, int h)
    {
        var (rx, ry) = Reference(Kind, w, h);
        Frames.Add(new DrawingFrame(label, new PixelArt(w, h, rx, ry)));
    }

    /// <summary>改畫這隻寵物身上原本就有的東西。</summary>
    public static Drawing Open(PetDraft d, DrawingTarget target)
    {
        var eff = d.Effective;
        var dr = new Drawing(target.Kind, false);
        switch (target.Kind)
        {
            case DrawKind.Eyes:
            {
                var names = new[] { "open", "half", "closed" }.Select(k => LeftStamp(eff["face"]?["eyes"]?[k])).ToArray();
                dr.Load(d, new[] { "睜開", "半閉", "閉上" }, names, 7, 7);
                var open = dr.Frames[0].Art;
                dr.AutoBlink = Blink.Half(open).SameAs(dr.Frames[1].Art) && Blink.Closed(open).SameAs(dr.Frames[2].Art);
                dr.Refresh();
                break;
            }
            case DrawKind.Mouth:
                dr.Load(d, new[] { "嘴巴" }, new[] { DecoJson.Str(eff["face"]?["mouths"]?["smile"]) }, 7, 5);
                break;
            case DrawKind.Pattern:
            {
                var arr = DecoJson.Array(eff, "patterns");
                if (target.Index < 0 || target.Index >= arr.Count || arr[target.Index] is not JsonObject p)
                    throw new ArgumentException("找不到這個花紋", nameof(target));
                dr._patternIndex = target.Index;
                dr.X = DecoJson.Num(p["x"], 0);
                dr.Y = DecoJson.Num(p["y"], 0.5);
                dr.Load(d, new[] { "花紋" }, new[] { DecoJson.Str(p["stamp"]) }, 11, 11);
                break;
            }
            case DrawKind.Inner:
            {
                if (eff["inner"] is not JsonObject inner) throw new ArgumentException("這隻寵物身體裡沒有東西", nameof(target));
                var names = DecoJson.Array(inner, "stamps").Select(DecoJson.Str).Take(4).ToArray();
                dr.Load(d, names.Select((_, i) => $"樣子 {i + 1}").ToArray(), names, 7, 7);
                dr.Label = DecoJson.Str(inner["label"]) ?? "身體裡的小東西";
                dr.Motion = DecoJson.Str(inner["motion"]) == "twinkle" ? "twinkle" : "rise";
                dr.Count = (int)DecoJson.Num(inner["count"], 3);
                break;
            }
            case DrawKind.Accessory:
            {
                var acc = DecoJson.Array(eff, "accessories").OfType<JsonObject>().FirstOrDefault(a => DecoJson.Str(a["id"]) == target.Key)
                          ?? throw new ArgumentException("找不到這個配件", nameof(target));
                dr._id = target.Key;
                var variants = acc["stamps"] as JsonObject;
                var center = DecoJson.Str(variants?["center"]) ?? DecoJson.Str(acc["stamp"]);
                dr.Load(d, new[] { "配件" }, new[] { center }, 15, 13);
                dr.Label = DecoJson.Str(acc["label"]) ?? target.Key!;
                dr.Anchor = DecoJson.Str(acc["anchor"]) ?? "top";
                var (ox, oy) = DecoJson.Pair(acc["offset"]);
                dr.X = ox;
                dr.Y = -oy;
                dr.AutoTilt = variants?["left"] != null || variants?["right"] != null;
                foreach (var v in new[] { "left", "right" })
                    if (DecoJson.Str(variants?[v]) is { } s) dr._seen.Add(s);
                if (DecoJson.Str(variants?["left"]) is { } l && DecoJson.Str(variants?["right"]) is { } r) dr._origTilt = (l, r);
                // 原本的左右傾斜是這隻寵物自己的、只有這裡用到：重新產生時直接改它們，名稱不變
                foreach (var (tilt, v) in new[] { (dr._tiltLeft, "left"), (dr._tiltRight, "right") })
                    if (DecoJson.Str(variants?[v]) is { } s && s != center)
                    {
                        tilt.Original = s;
                        tilt.Reusable = DecoJson.OwnOnly(d, "stamps", s) && DecoJson.ReferenceCount(d.Effective, s) == 1;
                    }
                break;
            }
            case DrawKind.Effect:
            {
                var fx = (eff["effects"] as JsonObject)?[target.Key ?? ""] as JsonObject ?? throw new ArgumentException("找不到這個特效", nameof(target));
                dr._id = target.Key;
                var names = DecoJson.Array(fx, "frames").Select(DecoJson.Str).Take(6).ToArray();
                dr.Load(d, names.Select((_, i) => $"第 {i + 1} 格").ToArray(), names, 9, 9);
                dr.Label = DecoJson.Str(fx["label"]) ?? target.Key!;
                dr.Motion = MotionOf(fx);
                dr._originalMotion = MotionPart(fx);
                dr.Count = (int)DecoJson.Num(fx["count"], 1);
                var entry = DecoJson.Array(eff, "ambient").OfType<JsonObject>().FirstOrDefault(a => DecoJson.Str(a["fx"]) == target.Key);
                if (entry != null)
                {
                    var every = DecoJson.Every(entry);
                    dr.Every = Math.Round((every.Min + every.Max) / 2, 2);
                }
                break;
            }
        }
        dr._labelAtOpen = dr.Label;
        return dr;
    }

    /// <summary>讀進幾張像素圖：全部放在同樣大小的畫布、對齊點對在同一格（有放不下的就一起變大）。</summary>
    private void Load(PetDraft d, string[] labels, string?[] names, int w, int h)
    {
        var eff = d.Effective;
        var stamps = eff["stamps"] as JsonObject ?? new JsonObject();
        var (rx, ry) = Reference(Kind, w, h);
        var nodes = names.Select(n => n != null ? stamps[n] : null).ToArray();
        for (int pass = 0; pass < 2; pass++)
            foreach (var node in nodes)
            {
                var art = PixelArt.Place(node, w, h, rx, ry);
                (w, h, rx, ry) = (art.Width, art.Height, art.PivotX, art.PivotY);
            }
        for (int i = 0; i < names.Length; i++)
        {
            var art = nodes[i] != null ? PixelArt.Place(nodes[i], w, h, rx, ry) : new PixelArt(w, h, rx, ry);
            var f = new DrawingFrame(labels[i], art)
            {
                Original = names[i],
                OriginalNode = nodes[i]?.DeepClone(),
                Loaded = art.Clone(),
            };
            if (names[i] is { } n)
            {
                f.Reusable = DecoJson.OwnOnly(d, "stamps", n) && DecoJson.ReferenceCount(eff, n) == 1;
                _seen.Add(n);
            }
            Frames.Add(f);
        }
    }

    private static string? LeftStamp(JsonNode? n) => n is JsonArray a && a.Count > 0 ? DecoJson.Str(a[0]) : DecoJson.Str(n);

    private static string MotionOf(JsonObject fx)
    {
        var mine = MotionPart(fx);
        foreach (var m in EffectMotions)
            if (SameJson(mine, MotionPart(m.Params))) return m.Id;
        return KeepMotion;
    }

    /// <summary>特效裡和動作有關的欄位（依名稱排序，比對用）。</summary>
    private static JsonObject MotionPart(JsonObject fx)
        => new(MotionKeys.Where(k => fx[k] != null).OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => KeyValuePair.Create(k, (JsonNode?)fx[k]!.DeepClone())));

    /// <summary>某種東西的畫布上，對齊點在哪一格。</summary>
    public static (int X, int Y) Reference(DrawKind kind, int w, int h) => kind switch
    {
        DrawKind.Mouth => (w / 2, Math.Min(1, h - 1)),
        DrawKind.Accessory => (w / 2, h - 1),
        _ => (w / 2, h / 2),
    };

    // ───────── 這隻寵物身上有什麼可以改畫 ─────────

    /// <summary>這隻寵物身上可以改畫的東西（眼睛、嘴巴、每個花紋、身體裡的東西、每個配件、每個平常的特效）。</summary>
    public static IReadOnlyList<DrawingTarget> Existing(PetDraft d)
    {
        var eff = d.Effective;
        var list = new List<DrawingTarget>
        {
            new(DrawKind.Eyes, "眼睛：" + (FaceStyles.CurrentEyes(d)?.Label ?? "自己畫的")),
            new(DrawKind.Mouth, "嘴巴：" + (FaceStyles.CurrentMouth(d)?.Label ?? "自己畫的")),
        };
        var patterns = DecoJson.Array(eff, "patterns");
        for (int i = 0; i < patterns.Count; i++)
            if (patterns[i] is JsonObject p && DecoJson.Str(p["stamp"]) != null)
                list.Add(new(DrawKind.Pattern, $"花紋 {i + 1}", i));
        if (eff["inner"] is JsonObject inner && DecoJson.Array(inner, "stamps").Count > 0)
            list.Add(new(DrawKind.Inner, "身體裡的東西：" + (DecoJson.Str(inner["label"]) ?? "小東西")));
        foreach (var a in DecoJson.Array(eff, "accessories").OfType<JsonObject>())
            if (DecoJson.Str(a["id"]) is { } id)
                list.Add(new(DrawKind.Accessory, "配件：" + (DecoJson.Str(a["label"]) ?? id), Key: id));
        var effects = eff["effects"] as JsonObject;
        foreach (var fx in DecoJson.Array(eff, "ambient").OfType<JsonObject>().Select(a => DecoJson.Str(a["fx"])).OfType<string>().Distinct())
            if (effects?[fx] is JsonObject e)
                list.Add(new(DrawKind.Effect, "特效：" + (DecoJson.Str(e["label"]) ?? fx), Key: fx));
        return list;
    }

    // ───────── 影格 ─────────

    /// <summary>重新產生自動的影格（自動眨眼）。改了畫之後、顯示之前呼叫。</summary>
    public void Refresh()
    {
        if (Kind != DrawKind.Eyes || Frames.Count < 3) return;
        Frames[1].Derived = Frames[2].Derived = AutoBlink;
        if (!AutoBlink) return;
        Frames[1].Art = Blink.Half(Frames[0].Art);
        Frames[2].Art = Blink.Closed(Frames[0].Art);
    }

    /// <summary>在 <paramref name="index"/> 後面加一格（<paramref name="copy"/> = 複製那一格）。回傳新影格的位置。</summary>
    public int AddFrame(int index, bool copy)
    {
        if (!CanAddFrames || Frames.Count >= MaxFrames) throw new InvalidOperationException($"最多 {MaxFrames} 格");
        index = Math.Clamp(index, 0, Frames.Count - 1);
        var src = Frames[index].Art;
        var art = copy ? src.Clone() : new PixelArt(src.Width, src.Height, src.PivotX, src.PivotY);
        Frames.Insert(index + 1, new DrawingFrame("", art));
        Relabel();
        return index + 1;
    }

    public void RemoveFrame(int index)
    {
        if (!CanAddFrames || Frames.Count <= 1) throw new InvalidOperationException("至少要有一格");
        Frames.RemoveAt(index);
        Relabel();
    }

    private void Relabel()
    {
        for (int i = 0; i < Frames.Count; i++)
            Frames[i].Label = Kind == DrawKind.Inner ? $"樣子 {i + 1}" : $"第 {i + 1} 格";
    }

    /// <summary>換畫布大小（所有影格一起換；內容跟著對齊點走）。</summary>
    public void Resize(int w, int h)
    {
        w = Math.Clamp(w, 1, PixelArt.MaxSize);
        h = Math.Clamp(h, 1, PixelArt.MaxSize);
        var (rx, ry) = Reference(Kind, w, h);
        foreach (var f in Frames)
        {
            f.Art = f.Art.Resized(w, h, rx, ry);
            if (f.Loaded != null) f.Loaded = f.Loaded.Resized(w, h, rx, ry);
        }
    }

    public DrawingState Snapshot() => new(Frames.Select(f => f.Clone()).ToList());

    public void Restore(DrawingState state)
    {
        Frames.Clear();
        Frames.AddRange(state.Frames.Select(f => f.Clone()));
        Refresh();
    }

    // ───────── 顏色 ─────────

    /// <summary>可以用的顏色：身體的色階、臉的顏色、其他（含這次新增的）。</summary>
    public IReadOnlyList<PaletteSwatch> Swatches(PetDraft d)
    {
        var palette = d.Effective["palette"] as JsonObject ?? new JsonObject();
        var cycles = d.Effective["paletteCycle"] as JsonObject;
        var list = new List<PaletteSwatch>();
        var done = new HashSet<char>();
        void Add(char k, string group, string hint)
        {
            if (done.Contains(k) || !Argb.TryParse(DecoJson.Str(palette[k.ToString()]), out var c)) return;
            if (cycles?.ContainsKey(k.ToString()) == true) hint = (hint.Length > 0 ? hint + "；" : "") + "會自己變色";
            list.Add(new PaletteSwatch(k, c, group, hint));
            done.Add(k);
        }
        foreach (var k in DecorationCopier.BodyKeys) Add(k, "身體", k is 'K' or 'k' ? "外框：換身體顏色時會跟著變" : "身體的色階：換身體顏色時會跟著變");
        Add('E', "臉", "眼睛、嘴巴的顏色（一鍵配色會改）");
        Add('W', "臉", "眼睛的亮點（一鍵配色會改）");
        Add('M', "臉", "嘴巴裡面（一鍵配色會改）");
        Add('T', "臉", "舌頭");
        Add('P', "臉", "腮紅（半透明）");
        foreach (var (key, _) in palette)
            if (key.Length == 1 && !_newColors.ContainsKey(key[0])) Add(key[0], "其他", "");
        foreach (var (k, c) in _newColors)
            if (!done.Contains(k)) list.Add(new PaletteSwatch(k, c, "新顏色", "這次新增的顏色"));
        return list;
    }

    /// <summary>某個字元現在的顏色。</summary>
    public uint? ColorOf(PetDraft d, char key)
        => _newColors.TryGetValue(key, out var c) ? c : d.GetColor(key);

    /// <summary>
    /// 加一個顏色，回傳它的字元。已經有一模一樣的顏色（而且不是身體、臉的顏色）就直接用那個。
    /// 套用時只會寫進真的有用到的。
    /// </summary>
    public char AddColor(PetDraft d, uint color)
    {
        var palette = d.Effective["palette"] as JsonObject ?? new JsonObject();
        var cycles = d.Effective["paletteCycle"] as JsonObject;
        foreach (var (key, value) in palette)
        {
            if (key.Length != 1 || DecorationCopier.BodyKeys.Contains(key[0]) || DecorationCopier.FaceKeys.Contains(key[0])) continue;
            if (cycles?.ContainsKey(key) == true) continue;
            if (Argb.TryParse(DecoJson.Str(value), out var c) && c == color) return key[0];
        }
        foreach (var (k, c) in _newColors)
            if (c == color) return k;
        char free = DecorationCopier.Spare.FirstOrDefault(ch => !palette.ContainsKey(ch.ToString()) && !_newColors.ContainsKey(ch));
        if (free == '\0') throw new InvalidOperationException("調色盤可用的字元用完了，請改用現有的顏色");
        _newColors[free] = color;
        return free;
    }

    /// <summary>改這次新增的顏色（其他顏色請到「外觀與個性」改，因為整隻寵物都會變）。</summary>
    public bool SetNewColor(char key, uint color)
    {
        if (!_newColors.ContainsKey(key)) return false;
        _newColors[key] = color;
        return true;
    }

    public bool IsNewColor(char key) => _newColors.ContainsKey(key);

    // ───────── 寫進寵物 ─────────

    /// <summary>寫進寵物（可以重複呼叫：之後的呼叫會更新同一個東西）。</summary>
    public void Apply(PetDraft d)
    {
        Refresh();
        var eff = d.Effective;
        var stamps = eff["stamps"] as JsonObject ?? new JsonObject();

        // 要寫的像素圖：影格 + 配件自動傾斜的左右兩張
        var outputs = new List<(DrawingFrame Frame, string Hint)>();
        for (int i = 0; i < Frames.Count; i++) outputs.Add((Frames[i], NameHint(i)));
        // 配件本身沒改：原本手繪的傾斜保留
        bool keepTilt = Kind == DrawKind.Accessory && AutoTilt && _origTilt != null && Frames[0].Art.SameAs(Frames[0].Loaded);
        if (Kind == DrawKind.Accessory && AutoTilt && !keepTilt)
        {
            _tiltLeft.Art = Tilt(Frames[0].Art, -1);
            _tiltRight.Art = Tilt(Frames[0].Art, 1);
            outputs.Add((_tiltLeft, _id + "_l"));
            outputs.Add((_tiltRight, _id + "_r"));
        }

        // 這次可能會改寫的名稱：找「一模一樣的現有像素圖」時不能用它們（內容等一下就變了）
        var mine = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (f, _) in outputs)
        {
            if (f.Reusable && f.Original != null) mine.Add(f.Original);
            if (f.Created != null) mine.Add(f.Created);
        }

        // 現有的像素圖（不算這次會改寫的）：形狀和對齊點一樣就直接用
        var existing = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (n, node) in stamps)
            if (node != null && !mine.Contains(n)) existing.TryAdd(Canon(node), n);

        var writes = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        var names = new List<string>();
        var byCanon = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (f, hint) in outputs)
        {
            var node = f.Art.ToStamp();
            var canon = Canon(node);
            string name;
            if (f.Original != null && f.Loaded != null && f.Art.SameAs(f.Loaded))
            {
                name = f.Original;
                if (f.Reusable && f.OriginalNode != null && !SameJson(stamps[name], f.OriginalNode))
                    writes[name] = f.OriginalNode.DeepClone();
            }
            else if (byCanon.TryGetValue(canon, out var dup)) name = dup;
            else if (existing.TryGetValue(canon, out var same)) name = same;
            else
            {
                name = f.Reusable && f.Original != null
                    ? f.Original
                    : f.Created ??= DecoJson.Unique(hint, n => stamps.ContainsKey(n) || writes.ContainsKey(n) || outputs.Any(o => o.Frame != f && o.Frame.Created == n));
                if (!SameJson(stamps[name], node)) writes[name] = node;
            }
            byCanon.TryAdd(canon, name);
            names.Add(name);
            _seen.Add(name);
        }

        var used = new HashSet<char>(outputs.SelectMany(o => o.Frame.Art.UsedKeys));
        d.Batch(() =>
        {
            foreach (var (k, c) in _newColors)
            {
                if (used.Contains(k)) d.SetColor(k, c);
                else if (DecoJson.OwnOnly(d, "palette", k.ToString())) d.Reset($"palette.{k}");
            }
            foreach (var (name, node) in writes) d.Set($"stamps.{name}", node);
            if (keepTilt) names.AddRange(new[] { _origTilt!.Value.Left, _origTilt.Value.Right });
            WriteReferences(d, eff, names);
        });
        DecoJson.CollectGarbage(d, Array.Empty<string>(), _seen.Where(s => !names.Contains(s)).ToList());
    }

    private static bool SameJson(JsonNode? a, JsonNode? b) => a?.ToJsonString() == b?.ToJsonString();

    /// <summary>比對用：去掉四周的空白、換算對齊點之後的樣子（["..","EE"] 和 ["EE"] 對齊點往上一格是同一張）。</summary>
    private static string Canon(JsonNode stamp) => DecoJson.StampCanon(PixelArt.FromStamp(stamp).ToStamp());

    private string NameHint(int frame) => Kind switch
    {
        DrawKind.Eyes => "my_eye_" + (frame switch { 0 => "open", 1 => "half", _ => "closed" }),
        DrawKind.Mouth => "my_mouth",
        DrawKind.Pattern => "my_pattern",
        DrawKind.Inner => "my_inner",
        DrawKind.Accessory => _id + "_c",
        _ => $"{_id}_{frame + 1}",
    };

    private void WriteReferences(PetDraft d, JsonObject eff, List<string> names)
    {
        switch (Kind)
        {
            case DrawKind.Eyes:
                d.SetString("face.eyes.open", names[0]);
                d.SetString("face.eyes.half", names[1]);
                d.SetString("face.eyes.closed", names[2]);
                break;
            case DrawKind.Mouth:
                d.SetString("face.mouths.smile", names[0]);
                break;
            case DrawKind.Pattern:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "patterns").DeepClone();
                if (_patternIndex < 0 || _patternIndex >= arr.Count || arr[_patternIndex] is not JsonObject p)
                {
                    p = new JsonObject();
                    arr.Add(p);
                    _patternIndex = arr.Count - 1;
                }
                p["stamp"] = names[0];
                SetNumber(p, "x", Math.Clamp(X, -1.2, 1.2), 0);
                SetNumber(p, "y", Math.Clamp(Y, 0, 1), 0.5);
                d.Set("patterns", arr);
                break;
            }
            case DrawKind.Inner:
            {
                // 改原本的：保留其他欄位；新畫的：每個欄位都寫，才不會和繼承的混在一起
                var inner = !IsNew && eff["inner"] is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
                WriteLabel(inner);
                inner["stamps"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
                SetNumber(inner, "count", Math.Clamp(Count, 1, 12), 3);
                if (inner.ContainsKey("motion") || Motion != "rise") inner["motion"] = Motion == "twinkle" ? "twinkle" : "rise";
                if (IsNew)
                {
                    inner["speed"] = 5.0;
                    inner["frameTime"] = Motion == "twinkle" ? 0.2 : 0.5;
                }
                if (d.GetInherited("inner") is JsonObject parent && parent.Any(kv => !inner.ContainsKey(kv.Key)))
                    inner[JsonMerge.ReplaceMarker] = true;
                d.Set("inner", inner);
                break;
            }
            case DrawKind.Accessory:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "accessories").DeepClone();
                var acc = arr.OfType<JsonObject>().FirstOrDefault(a => DecoJson.Str(a["id"]) == _id);
                bool added = acc == null;
                acc ??= new JsonObject { ["id"] = _id };
                WriteLabel(acc);
                if (acc.ContainsKey("anchor") || Anchor != "top") acc["anchor"] = Anchor;
                var (ox, oy) = DecoJson.Pair(acc["offset"]);
                double nx = NoNegZero(Math.Round(X)), ny = NoNegZero(Math.Round(-Y));
                if (acc.ContainsKey("offset") || nx != 0 || ny != 0)
                    if (acc["offset"] == null || nx != ox || ny != oy) acc["offset"] = new JsonArray(nx, ny);
                var variants = acc["stamps"] as JsonObject ?? new JsonObject();
                acc.Remove("stamp");
                variants["center"] = names[0];
                if (AutoTilt)
                {
                    variants["left"] = names[1];
                    variants["right"] = names[2];
                }
                else
                {
                    variants.Remove("left");
                    variants.Remove("right");
                }
                acc["stamps"] = variants;
                if (acc["spring"] == null && acc["orbit"] == null) acc["spring"] = DefaultSpring.DeepClone();
                if (added) arr.Add(acc);
                d.Set("accessories", arr);
                if (DecoJson.HasNullAccTracks(d.Own, _id!)) d.Edit(own => DecoJson.RemoveNullAccTracks(own, _id!));
                break;
            }
            case DrawKind.Effect:
            {
                var old = (eff["effects"] as JsonObject)?[_id!] as JsonObject;
                var fx = old != null ? (JsonObject)old.DeepClone() : new JsonObject();
                WriteLabel(fx);
                fx["frames"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
                var motion = EffectMotions.FirstOrDefault(m => m.Id == Motion)?.Params ?? (old == null ? EffectMotions[0].Params : _originalMotion);
                if (motion != null && (old == null || !SameJson(MotionPart(old), MotionPart(motion))))
                {
                    foreach (var k in MotionKeys) fx.Remove(k);
                    foreach (var (k, v) in motion) fx[k] = v?.DeepClone();
                }
                if (fx.ContainsKey("count")) fx.Remove("count");
                if (Count != 1 || old?["count"] != null) fx["count"] = (double)Math.Clamp(Count, 1, 6);
                d.Set($"effects.{_id}", fx);

                var arr = (JsonArray)DecoJson.Array(eff, "ambient").DeepClone();
                var entry = arr.OfType<JsonObject>().FirstOrDefault(a => DecoJson.Str(a["fx"]) == _id);
                double ratio = 2;
                if (entry == null) arr.Add(entry = new JsonObject { ["fx"] = _id });
                else
                {
                    var every = DecoJson.Every(entry);
                    if (every.Min > 0) ratio = every.Max / every.Min;
                    if (Math.Abs((every.Min + every.Max) / 2 - Every) < 0.01) ratio = -1; // 沒改：原封不動
                }
                if (ratio > 0)
                {
                    double avg = Math.Clamp(Every, 0.2, 60);
                    double min = 2 * avg / (1 + ratio);
                    entry["every"] = new JsonArray(Math.Round(min, 2), Math.Round(min * ratio, 2));
                }
                d.Set("ambient", arr);
                break;
            }
        }
    }

    /// <summary>名稱：原本沒寫、也沒改的不要多寫一個欄位。</summary>
    private void WriteLabel(JsonObject o)
    {
        if (IsNew || o.ContainsKey("label") || Label != _labelAtOpen) o["label"] = Label;
    }

    /// <summary>-0 寫進檔案會變成「-0」：換成 0。</summary>
    private static double NoNegZero(double v) => v == 0 ? 0 : v;

    /// <summary>寫一個數字：原本沒寫、而且等於預設值時不寫。</summary>
    private static void SetNumber(JsonObject o, string key, double value, double fallback)
    {
        value = NoNegZero(Math.Round(value, 3));
        if (o.ContainsKey(key) ? DecoJson.Num(o[key], fallback) != value : value != fallback) o[key] = value;
    }

    // ───────── 拿掉 ─────────

    /// <summary>可以拿掉（眼睛、嘴巴是「恢復成繼承的樣子」）。</summary>
    public bool CanRemove(PetDraft d) => Kind switch
    {
        DrawKind.Eyes => d.IsOverridden("face.eyes.open") || d.IsOverridden("face.eyes.half") || d.IsOverridden("face.eyes.closed"),
        DrawKind.Mouth => d.IsOverridden("face.mouths.smile"),
        _ => !IsNew || _patternIndex >= 0 || Exists(d),
    };

    private bool Exists(PetDraft d) => Kind switch
    {
        DrawKind.Accessory => DecoJson.Array(d.Effective, "accessories").OfType<JsonObject>().Any(a => DecoJson.Str(a["id"]) == _id),
        DrawKind.Effect => (d.Effective["effects"] as JsonObject)?.ContainsKey(_id!) == true,
        DrawKind.Inner => d.Effective["inner"] is JsonObject,
        _ => false,
    };

    /// <summary>從寵物身上拿掉（只有它用到的像素圖、顏色也一起清掉）。</summary>
    public void Remove(PetDraft d)
    {
        var eff = d.Effective;
        var effects = new List<string>();
        foreach (var f in Frames)
        {
            if (f.Original != null) _seen.Add(f.Original);
            if (f.Created != null) _seen.Add(f.Created);
        }
        switch (Kind)
        {
            case DrawKind.Eyes:
                d.Batch(() =>
                {
                    d.Reset("face.eyes.open");
                    d.Reset("face.eyes.half");
                    d.Reset("face.eyes.closed");
                });
                break;
            case DrawKind.Mouth:
                d.Reset("face.mouths.smile");
                break;
            case DrawKind.Pattern:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "patterns").DeepClone();
                if (_patternIndex < 0 || _patternIndex >= arr.Count) return;
                arr.RemoveAt(_patternIndex);
                _patternIndex = -1;
                DecoJson.SetList(d, "patterns", arr);
                break;
            }
            case DrawKind.Inner:
                if (eff["inner"] is JsonObject inner)
                    foreach (var s in DecoJson.Array(inner, "stamps").Select(DecoJson.Str).OfType<string>()) _seen.Add(s);
                if (d.GetInherited("inner") is JsonObject) d.Set("inner", null);
                else d.Reset("inner");
                break;
            case DrawKind.Accessory:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "accessories").DeepClone();
                var acc = arr.OfType<JsonObject>().FirstOrDefault(a => DecoJson.Str(a["id"]) == _id);
                if (acc == null) return;
                foreach (var s in DecoJson.AccessoryStamps(acc)) _seen.Add(s);
                arr.Remove(acc);
                d.Batch(() =>
                {
                    DecoJson.SetList(d, "accessories", arr);
                    DecoJson.DisableAccTracks(d, eff, _id!);
                });
                break;
            }
            case DrawKind.Effect:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "ambient").DeepClone();
                foreach (var a in arr.OfType<JsonObject>().Where(a => DecoJson.Str(a["fx"]) == _id).ToList()) arr.Remove(a);
                DecoJson.SetList(d, "ambient", arr);
                effects.Add(_id!);
                break;
            }
        }
        DecoJson.CollectGarbage(d, effects, _seen.ToList());
    }

    // ───────── 自動產生的影格 ─────────

    /// <summary>配件隨慣性傾斜的樣子：越上面歪越多（根部不動）。</summary>
    public static PixelArt Tilt(PixelArt art, int dir)
    {
        int top = art.Bounds() is { } b ? b.Y : 0;
        int span = Math.Max(1, art.PivotY - top);
        int max = span >= 8 ? 2 : 1;
        var result = new PixelArt(Math.Min(PixelArt.MaxSize, art.Width + max * 2), art.Height, art.PivotX + max, art.PivotY);
        for (int y = 0; y < art.Height; y++)
        {
            int shift = y >= art.PivotY ? 0 : (int)Math.Round(dir * (double)(art.PivotY - y) * max / span, MidpointRounding.AwayFromZero);
            for (int x = 0; x < art.Width; x++)
                if (art[x, y] != PixelArt.Clear) result[x + max + shift, y] = art[x, y];
        }
        return result;
    }
}

/// <summary>由睜開的眼睛自動產生眨眼用的半閉、閉上（和範本的眼睛同樣的做法）。</summary>
public static class Blink
{
    /// <summary>半閉：只留下面一半。</summary>
    public static PixelArt Half(PixelArt open)
    {
        var half = open.Clone();
        if (open.Bounds() is not { } b) return half;
        int keep = (b.Height + 1) / 2;
        int firstKept = b.Y + b.Height - keep;
        for (int y = 0; y < firstKept; y++)
            for (int x = 0; x < open.Width; x++) half[x, y] = PixelArt.Clear;
        return half;
    }

    /// <summary>閉上：最下面一列畫成一條線（用眼睛最下面最多的顏色）。</summary>
    public static PixelArt Closed(PixelArt open)
    {
        var closed = new PixelArt(open.Width, open.Height, open.PivotX, open.PivotY);
        if (open.Bounds() is not { } b) return closed;
        int bottom = b.Y + b.Height - 1;
        var counts = new Dictionary<char, int>();
        for (int x = 0; x < open.Width; x++)
            if (open[x, bottom] is var c && c != PixelArt.Clear) counts[c] = counts.GetValueOrDefault(c) + 1;
        char key = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
        for (int x = b.X; x < b.X + b.Width; x++) closed[x, bottom] = key;
        return closed;
    }
}

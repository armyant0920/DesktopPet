using System.Text.Json.Nodes;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Definitions;

/// <summary>
/// 一種寵物的完整定義（由 pets/&lt;id&gt;/pet.json 載入並套用繼承後的結果）。
/// 欄位說明請見 docs/PET_FORMAT.md。
/// </summary>
public sealed class PetDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Directory { get; init; } = "";
    public bool Abstract { get; init; }
    public string? Extends { get; init; }

    public CanvasDef Canvas { get; init; } = new();
    public Palette Palette { get; init; } = new();
    public List<PaletteCycleDef> PaletteCycles { get; init; } = new();
    public Dictionary<string, Stamp> Stamps { get; init; } = new();
    public BodyDef Body { get; init; } = new();
    public FaceDef Face { get; init; } = new();
    public List<PatternDef> Patterns { get; init; } = new();
    public InnerDef? Inner { get; init; }
    public List<AccessoryDef> Accessories { get; init; } = new();
    public Dictionary<string, EffectDef> Effects { get; init; } = new();
    public List<AmbientDef> Ambient { get; init; } = new();
    public MovementDef Movement { get; init; } = new();
    public Dictionary<string, Clip> Animations { get; init; } = new();
    public List<BehaviorConfig> Brain { get; init; } = new();

    /// <summary>合併繼承後的原始 JSON（給工具使用）。</summary>
    public JsonObject Raw { get; init; } = new();

    public Clip? Clip(string name) => Animations.TryGetValue(name, out var c) ? c : null;
}

public sealed class CanvasDef
{
    public int Width = 48;
    public int Height = 48;
    /// <summary>腳底中心在畫布上的位置（OriginX 是像素邊界，OriginY 是腳底那一列）。</summary>
    public int OriginX = 24;
    public int OriginY = 44;
}

public sealed class PaletteCycleDef
{
    public char Key;
    public uint[] Colors = Array.Empty<uint>();
    public double Period = 1;
    public bool Smooth;
}

public enum BodyShape { Blob }

public sealed class BodyDef
{
    public double Width = 24;
    public double Height = 19;
    /// <summary>最寬處的高度比例（0=底部, 1=頂部）。</summary>
    public double Center = 0.4;
    public double TopPower = 2.1;
    public double BottomPower = 3.0;
    /// <summary>下半部的下垂量（越大底部越平越寬）。</summary>
    public double Sag = 0.3;
    /// <summary>頂端尖角（0=圓頂）。</summary>
    public double Peak;
    public double SkirtAmplitude;
    public double SkirtWaves = 3;
    public double SkirtSpeed = 1;
    /// <summary>由暗到亮四個色階的調色盤字元。</summary>
    public char[] Ramp = { '1', '2', '3', '4' };
    public char Outline = 'K';
    public char OutlineLit = 'k';
    public double[] Thresholds = { -0.1, 0.28, 0.62 };
    public bool RimLight = true;
    public double Alpha = 1;
    public uint ShadowColor = 0x38000000;
    public bool Shadow = true;
    public string? HighlightStamp;
    public double HighlightX = -0.45;
    public double HighlightY = 0.74;
    public double JiggleFreq = 5;
    public double JiggleDamping = 0.18;
    public double SwayFreq = 3;
    public double SwayDamping = 0.25;
}

public sealed class FaceDef
{
    public double Y = 0.45;
    public int EyeSpacing = 8;
    public int MouthY = 4;
    public int Shift = 3;
    public string DefaultEyes = "open";
    public string DefaultMouth = "smile";
    /// <summary>表情名稱 → (左眼, 右眼)。</summary>
    public Dictionary<string, (Stamp Left, Stamp Right)> Eyes = new();
    public Dictionary<string, Stamp> Mouths = new();
    public Stamp? Blush;
    public int BlushDx = 3;
    public int BlushDy = 2;
    /// <summary>永遠顯示腮紅。</summary>
    public bool BlushAlways;
    public bool AutoBlink = true;
    public Range2 BlinkInterval = new(2.5, 6);
    public double DoubleBlinkChance = 0.2;
}

public sealed class PatternDef
{
    public Stamp Stamp = null!;
    /// <summary>-1..1，以半寬為單位。</summary>
    public double X;
    /// <summary>0..1，以身高為單位。</summary>
    public double Y;
}

public sealed class InnerDef
{
    public Stamp[] Stamps = Array.Empty<Stamp>();
    public int Count = 3;
    /// <summary>rise：由下往上冒（泡泡）；twinkle：原地閃爍（星星）。</summary>
    public string Motion = "rise";
    public double Speed = 5;
    public double FrameTime = 0.25;
}

public sealed class AccessoryDef
{
    public string Id = "";
    /// <summary>top / face / center / bottom</summary>
    public string Anchor = "top";
    public double X;
    public double Y;
    /// <summary>front / back</summary>
    public string Layer = "front";
    /// <summary>變體名稱 → Stamp。必須有 "center"；可選 "left" / "right"（隨慣性傾斜時使用）。</summary>
    public Dictionary<string, Stamp> Stamps = new();
    public double Stiffness = 160;
    public double Damping = 10;
    public double MaxOffset = 3;
    public double TiltThreshold = 0.6;
    public bool FlipWithFacing;
    public double OrbitRadiusX;
    public double OrbitRadiusY;
    public double OrbitSpeed;
    public double Alpha = 1;
}

public sealed class EffectDef
{
    public string Name = "";
    public Stamp[] Frames = Array.Empty<Stamp>();
    /// <summary>每格時間；0 = 依生命週期平均分配。</summary>
    public double FrameTime;
    public Range2 Life = new(0.6, 0.6);
    /// <summary>feet / top / center / face / front / back</summary>
    public string Anchor = "top";
    public double OffsetX, OffsetY;
    public double SpreadX, SpreadY;
    public double VelX, VelY;
    public double VelSpreadX, VelSpreadY;
    public double Gravity;
    public double SwayAmp, SwayFreq = 1;
    public int Count = 1;
    /// <summary>true = 粒子留在原地（不跟著寵物移動）。</summary>
    public bool World;
    public bool Back;
    public bool BlinkOut = true;
    public bool FollowFacing = true;
    public bool Mirror;
}

public sealed class AmbientDef
{
    public string Fx = "";
    public Range2 Every = new(1, 2);
    /// <summary>只在這些動畫播放時觸發；空 = 不限。</summary>
    public HashSet<string> Clips = new();
    public bool WhileSleeping = true;
}

public enum MoveMode { Hop, Slide, Float }

public sealed class MovementDef
{
    public MoveMode Mode = MoveMode.Hop;
    /// <summary>移動速度（美術像素/秒）。</summary>
    public double Speed = 28;
    public double Accel = 120;
    public double Gravity = 620;
    /// <summary>跳躍時，弧線最高點比起點/終點中較高者再高出多少（美術像素）。</summary>
    public double JumpClearance = 10;
    /// <summary>一般跳躍能上升的最大高度（美術像素）。</summary>
    public double MaxRise = 60;
    /// <summary>蓄力大跳的最大高度（美術像素，0 = 不會大跳）。</summary>
    public double SuperRise = 110;
    public double MaxJumpDistance = 90;
    /// <summary>漂浮型：離地高度範圍（美術像素）。</summary>
    public Range2 FloatHeight = new(10, 70);
    public double Bounciness = 0.35;
    public double Weight = 1;
    /// <summary>爬視窗側邊的速度（美術像素/秒）；0 = 走路速度的 70%（至少 14）。</summary>
    public double ClimbSpeed;
}

public sealed class BehaviorConfig
{
    public string Name = "";
    public double Weight;
    public JsonObject Params = new();

    public double Num(string key, double fallback) =>
        Params[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;

    public Range2 Range(string key, Range2 fallback)
    {
        var n = Params[key];
        if (n is JsonValue v && v.TryGetValue<double>(out var d)) return Range2.Of(d);
        if (n is JsonArray a && a.Count == 2 && a[0] is JsonValue a0 && a[1] is JsonValue a1
            && a0.TryGetValue<double>(out var x) && a1.TryGetValue<double>(out var y)) return new Range2(x, y);
        return fallback;
    }

    public string? Str(string key) => Params[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>讀取 { "name": weight } 形式的權重表。</summary>
    public List<(string Name, double Weight)> Weights(string key)
    {
        var list = new List<(string, double)>();
        if (Params[key] is JsonObject o)
            foreach (var (k, v) in o)
                if (v is JsonValue jv && jv.TryGetValue<double>(out var w)) list.Add((k, w));
        if (Params[key] is JsonArray arr)
            foreach (var v in arr)
                if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) list.Add((s, 1));
        return list;
    }
}

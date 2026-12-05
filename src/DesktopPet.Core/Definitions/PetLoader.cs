using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Definitions;

public enum Severity { Warning, Error }

public sealed record Diagnostic(Severity Severity, string PetId, string Path, string Message)
{
    public override string ToString() => $"{(Severity == Severity.Error ? "錯誤" : "警告")} [{PetId}] {Path}: {Message}";
}

/// <summary>所有寵物定義的集合。可以從多個資料夾載入（後面的資料夾可覆蓋前面同 id 的寵物）。</summary>
public sealed class PetLibrary
{
    public static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public IReadOnlyDictionary<string, PetDefinition> All { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public IReadOnlyList<string> Directories { get; }

    private readonly Dictionary<string, (string Dir, JsonObject Json)> _raw;
    private readonly Dictionary<string, JsonObject> _merged;

    private PetLibrary(Dictionary<string, PetDefinition> all, List<Diagnostic> diags, List<string> dirs,
        Dictionary<string, (string Dir, JsonObject Json)> raw, Dictionary<string, JsonObject> merged)
    {
        All = all;
        Diagnostics = diags;
        Directories = dirs;
        _raw = raw;
        _merged = merged;
    }

    /// <summary>所有定義的 id（包含 abstract 範本與載入失敗的）。</summary>
    public IEnumerable<string> Ids => _raw.Keys;

    /// <summary>這隻寵物自己的 pet.json 內容（還沒套用繼承；回傳複本）。</summary>
    public JsonObject? OwnJson(string id) => _raw.TryGetValue(id, out var r) ? (JsonObject)r.Json.DeepClone() : null;

    /// <summary>套用繼承後的完整 JSON（回傳複本）。</summary>
    public JsonObject? ResolvedJson(string id) => _merged.TryGetValue(id, out var m) ? (JsonObject)m.DeepClone() : null;

    /// <summary>這隻寵物的 pet.json 所在資料夾。</summary>
    public string? SourceDirectory(string id) => _raw.TryGetValue(id, out var r) ? r.Dir : null;

    /// <summary>可放到桌面上的寵物（排除 abstract 範本），依 id 排序。</summary>
    public IEnumerable<PetDefinition> Playable => All.Values.Where(p => !p.Abstract).OrderBy(p => p.Id, StringComparer.Ordinal);

    public PetDefinition? Get(string id) => All.TryGetValue(id, out var d) && !d.Abstract ? d : null;
    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);

    public static PetLibrary Load(params string[] directories) => Load((IEnumerable<string>)directories);

    /// <summary>JsonNode 讀到重複的欄位時要等第一次存取才會出錯：讀檔時就先走過一遍。</summary>
    private static void CheckDuplicateKeys(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (_, v) in o) CheckDuplicateKeys(v);
                break;
            case JsonArray a:
                foreach (var v in a) CheckDuplicateKeys(v);
                break;
        }
    }

    public static PetLibrary Load(IEnumerable<string> directories)
    {
        var diags = new List<Diagnostic>();
        var raw = new Dictionary<string, (string Dir, JsonObject Json)>(StringComparer.Ordinal);
        var dirs = new List<string>();
        foreach (var root in directories)
        {
            if (string.IsNullOrWhiteSpace(root) || !System.IO.Directory.Exists(root)) continue;
            dirs.Add(Path.GetFullPath(root));
            foreach (var dir in System.IO.Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                var file = Path.Combine(dir, "pet.json");
                if (!File.Exists(file)) continue;
                var id = Path.GetFileName(dir);
                try
                {
                    var node = JsonNode.Parse(File.ReadAllText(file), null, JsonOptions);
                    if (node is not JsonObject obj)
                    {
                        diags.Add(new(Severity.Error, id, "", "pet.json 最外層必須是物件 { }"));
                        continue;
                    }
                    CheckDuplicateKeys(obj);
                    raw[id] = (dir, obj);
                }
                catch (ArgumentException ex) when (ex.Message.Contains("same key", StringComparison.Ordinal))
                {
                    diags.Add(new(Severity.Error, id, "", "JSON 格式錯誤：同一個物件裡有重複的欄位（" + ex.Message + "）"));
                }
                catch (Exception ex)
                {
                    diags.Add(new(Severity.Error, id, "", "JSON 格式錯誤：" + ex.Message));
                }
            }
        }

        var merged = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        JsonObject? Resolve(string id, HashSet<string> stack)
        {
            if (merged.TryGetValue(id, out var m)) return m;
            if (!raw.TryGetValue(id, out var r)) return null;
            if (!stack.Add(id))
            {
                diags.Add(new(Severity.Error, id, "extends", "繼承形成循環：" + string.Join(" → ", stack)));
                return null;
            }
            JsonObject result;
            var parentId = (r.Json["extends"] as JsonValue)?.GetValue<string>();
            if (parentId != null)
            {
                var parent = Resolve(parentId, stack);
                if (parent == null)
                {
                    diags.Add(new(Severity.Error, id, "extends", $"找不到要繼承的寵物「{parentId}」"));
                    result = (JsonObject)r.Json.DeepClone();
                }
                else
                {
                    var p = (JsonObject)parent.DeepClone();
                    p.Remove("abstract");
                    result = JsonMerge.Merge(p, r.Json);
                }
            }
            else result = JsonMerge.StripMarkers((JsonObject)r.Json.DeepClone());
            stack.Remove(id);
            merged[id] = result;
            return result;
        }

        var all = new Dictionary<string, PetDefinition>(StringComparer.Ordinal);
        foreach (var id in raw.Keys)
        {
            var json = Resolve(id, new HashSet<string>());
            if (json == null) continue;
            try
            {
                var def = new DefinitionParser(id, raw[id].Dir, json, diags).Parse();
                all[id] = def;
            }
            catch (Exception ex)
            {
                diags.Add(new(Severity.Error, id, "", "載入失敗：" + ex.Message));
            }
        }
        return new PetLibrary(all, diags, dirs, raw, merged);
    }
}

public static class JsonMerge
{
    public const string ReplaceMarker = "$replace";

    /// <summary>深層合併：物件逐欄合併；陣列與數值直接取代；值為 null 代表刪除；物件內含 "$replace": true 時整個取代。</summary>
    public static JsonObject Merge(JsonObject parent, JsonObject child)
    {
        var result = (JsonObject)parent.DeepClone();
        foreach (var (key, value) in child)
        {
            if (key == ReplaceMarker || key == "$schema") continue;
            if (value is null)
            {
                result.Remove(key);
                continue;
            }
            if (value is JsonObject co && result[key] is JsonObject po && !IsReplace(co))
                result[key] = Merge(po, co);
            else
                result[key] = value is JsonObject o ? StripMarkers((JsonObject)o.DeepClone()) : value.DeepClone();
        }
        return result;
    }

    private static bool IsReplace(JsonObject o) => o[ReplaceMarker] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static JsonObject StripMarkers(JsonObject o)
    {
        o.Remove(ReplaceMarker);
        foreach (var (_, v) in o.ToList())
            if (v is JsonObject child) StripMarkers(child);
        return o;
    }
}

/// <summary>把合併後的 JSON 轉成 PetDefinition，並收集錯誤訊息（附 JSON 路徑，方便人和 AI 修正）。</summary>
internal sealed class DefinitionParser
{
    public static readonly HashSet<string> NumericChannels = new(StringComparer.Ordinal)
    {
        "squashX", "squashY", "lean", "hop", "shiftX", "wobble", "wobbleSpeed", "alpha", "dissolve",
        "lookX", "lookY", "drive", "faceY",
    };

    public static readonly HashSet<string> DiscreteChannels = new(StringComparer.Ordinal) { "eyes", "mouth", "blush" };

    private readonly string _id;
    private readonly string _dir;
    private readonly JsonObject _json;
    private readonly List<Diagnostic> _diags;
    private readonly Palette _palette = new();
    private readonly Dictionary<string, Stamp> _stamps = new(StringComparer.Ordinal);

    public DefinitionParser(string id, string dir, JsonObject json, List<Diagnostic> diags)
    {
        _id = id;
        _dir = dir;
        _json = json;
        _diags = diags;
    }

    private void Err(string path, string msg) => _diags.Add(new(Severity.Error, _id, path, msg));
    private void Warn(string path, string msg) => _diags.Add(new(Severity.Warning, _id, path, msg));

    public PetDefinition Parse()
    {
        bool isAbstract = Bool(_json["abstract"], false);
        ParsePalette();
        ParseStamps();

        var def = new PetDefinition
        {
            Id = _id,
            Name = Str(_json["name"]) ?? _id,
            Description = Str(_json["description"]) ?? "",
            Directory = _dir,
            Abstract = isAbstract,
            Extends = Str(_json["extends"]),
            Canvas = ParseCanvas(),
            Palette = _palette,
            PaletteCycles = ParsePaletteCycles(),
            Stamps = _stamps,
            Body = ParseBody(),
            Face = ParseFace(),
            Patterns = ParsePatterns(),
            Inner = ParseInner(),
            Accessories = ParseAccessories(),
            Effects = ParseEffects(),
            Ambient = ParseAmbient(),
            Movement = ParseMovement(),
            Animations = ParseAnimations(),
            Brain = ParseBrain(),
            Raw = _json,
        };
        Validate(def);
        return def;
    }

    // ───────── 基本型別 ─────────

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonNode? n, bool fallback) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private double Num(JsonNode? n, double fallback, string path)
    {
        if (n == null) return fallback;
        if (n is JsonValue v && v.TryGetValue<double>(out var d)) return d;
        Err(path, $"必須是數字，目前是 {n.ToJsonString()}");
        return fallback;
    }

    private Range2 Range(JsonNode? n, Range2 fallback, string path)
    {
        if (n == null) return fallback;
        if (n is JsonValue v && v.TryGetValue<double>(out var d)) return Range2.Of(d);
        if (n is JsonArray a && a.Count == 2)
            return new Range2(Num(a[0], fallback.Min, path + "[0]"), Num(a[1], fallback.Max, path + "[1]"));
        Err(path, "必須是數字或 [最小, 最大]");
        return fallback;
    }

    private (double X, double Y) Pair(JsonNode? n, (double, double) fallback, string path)
    {
        if (n == null) return fallback;
        if (n is JsonArray a && a.Count == 2) return (Num(a[0], 0, path + "[0]"), Num(a[1], 0, path + "[1]"));
        Err(path, "必須是 [x, y]");
        return fallback;
    }

    private char Key(JsonNode? n, char fallback, string path)
    {
        var s = Str(n);
        if (s == null) return fallback;
        if (s.Length != 1) { Err(path, "必須是單一字元（調色盤代號）"); return fallback; }
        if (!_palette.Has(s[0])) Err(path, $"調色盤中沒有「{s}」");
        return s[0];
    }

    private Stamp? StampRef(JsonNode? n, string path, bool required = true)
    {
        var s = Str(n);
        if (s == null)
        {
            if (required) Err(path, "需要 stamp 名稱");
            return null;
        }
        if (_stamps.TryGetValue(s, out var st)) return st;
        Err(path, $"找不到 stamp「{s}」");
        return null;
    }

    // ───────── 各區塊 ─────────

    private CanvasDef ParseCanvas()
    {
        var c = new CanvasDef();
        if (_json["canvas"] is JsonObject o)
        {
            c.Width = (int)Num(o["width"], c.Width, "canvas.width");
            c.Height = (int)Num(o["height"], c.Height, "canvas.height");
            c.OriginX = (int)Num(o["originX"], c.Width / 2, "canvas.originX");
            c.OriginY = (int)Num(o["originY"], c.Height - 4, "canvas.originY");
        }
        return c;
    }

    private void ParsePalette()
    {
        if (_json["palette"] is not JsonObject o) return;
        foreach (var (k, v) in o)
        {
            if (k.Length != 1 || !Palette.IsValidKey(k[0]))
            {
                Err($"palette.{k}", "調色盤代號必須是單一可見字元（不可用 '.' 或空白）");
                continue;
            }
            if (!Argb.TryParse(Str(v), out var c))
            {
                Err($"palette.{k}", "顏色格式應為 #rrggbb 或 #rrggbbaa");
                continue;
            }
            _palette[k[0]] = c;
        }
    }

    private List<PaletteCycleDef> ParsePaletteCycles()
    {
        var list = new List<PaletteCycleDef>();
        if (_json["paletteCycle"] is not JsonObject o) return list;
        foreach (var (k, v) in o)
        {
            string path = $"paletteCycle.{k}";
            if (k.Length != 1 || !_palette.Has(k[0])) { Err(path, "必須是調色盤中已存在的字元"); continue; }
            if (v is not JsonObject co) { Err(path, "必須是物件 { colors, period }"); continue; }
            var colors = new List<uint>();
            if (co["colors"] is JsonArray arr)
                foreach (var cn in arr)
                    if (Argb.TryParse(Str(cn), out var c)) colors.Add(c);
                    else Err(path + ".colors", "顏色格式錯誤");
            if (colors.Count == 0) { Err(path + ".colors", "至少需要一個顏色"); continue; }
            list.Add(new PaletteCycleDef
            {
                Key = k[0],
                Colors = colors.ToArray(),
                Period = Math.Max(0.05, Num(co["period"], 1, path + ".period")),
                Smooth = Bool(co["smooth"], false),
            });
        }
        return list;
    }

    private void ParseStamps()
    {
        if (_json["stamps"] is not JsonObject o) return;
        foreach (var (name, v) in o)
        {
            string path = $"stamps.{name}";
            JsonArray? rows = v as JsonArray;
            int? px = null, py = null;
            if (v is JsonObject so)
            {
                rows = so["rows"] as JsonArray;
                if (so["pivot"] is JsonArray pv && pv.Count == 2)
                {
                    px = (int)Num(pv[0], 0, path + ".pivot[0]");
                    py = (int)Num(pv[1], 0, path + ".pivot[1]");
                }
            }
            if (rows == null) { Err(path, "必須是字串陣列，或 { rows: [...], pivot: [x, y] }"); continue; }
            var lines = new List<string>();
            for (int i = 0; i < rows.Count; i++)
            {
                var line = Str(rows[i]);
                if (line == null) { Err($"{path}[{i}]", "每一列必須是字串"); line = ""; }
                foreach (var ch in line)
                    if (!Stamp.IsTransparent(ch) && !_palette.Has(ch))
                    {
                        Err($"{path}[{i}]", $"字元「{ch}」不在調色盤中");
                        break;
                    }
                lines.Add(line);
            }
            _stamps[name] = Stamp.FromRows(name, lines, px, py);
        }
    }

    private BodyDef ParseBody()
    {
        var b = new BodyDef();
        if (_json["body"] is not JsonObject o) return b;
        b.Width = Num(o["width"], b.Width, "body.width");
        b.Height = Num(o["height"], b.Height, "body.height");
        b.Center = Num(o["center"], b.Center, "body.center");
        b.TopPower = Num(o["topPower"], b.TopPower, "body.topPower");
        b.BottomPower = Num(o["bottomPower"], b.BottomPower, "body.bottomPower");
        b.Sag = Num(o["sag"], b.Sag, "body.sag");
        b.Peak = Num(o["peak"], b.Peak, "body.peak");
        if (o["skirt"] is JsonObject sk)
        {
            b.SkirtAmplitude = Num(sk["amplitude"], 0, "body.skirt.amplitude");
            b.SkirtWaves = Num(sk["waves"], 3, "body.skirt.waves");
            b.SkirtSpeed = Num(sk["speed"], 1, "body.skirt.speed");
        }
        if (Str(o["ramp"]) is { } ramp)
        {
            if (ramp.Length != 4) Err("body.ramp", "需要 4 個字元（由暗到亮），例如 \"1234\"");
            else
            {
                foreach (var ch in ramp)
                    if (!_palette.Has(ch)) Err("body.ramp", $"調色盤中沒有「{ch}」");
                b.Ramp = ramp.ToCharArray();
            }
        }
        b.Outline = Key(o["outline"], b.Outline, "body.outline");
        b.OutlineLit = Key(o["outlineLit"], b.OutlineLit, "body.outlineLit");
        if (o["thresholds"] is JsonArray th)
        {
            if (th.Count != 3) Err("body.thresholds", "需要 3 個數字（由小到大）");
            else b.Thresholds = new[] { Num(th[0], -0.1, "body.thresholds[0]"), Num(th[1], 0.3, "body.thresholds[1]"), Num(th[2], 0.6, "body.thresholds[2]") };
        }
        b.RimLight = Bool(o["rimLight"], b.RimLight);
        b.Alpha = Num(o["alpha"], b.Alpha, "body.alpha");
        if (o["shadow"] is JsonValue sv)
        {
            if (sv.TryGetValue<bool>(out var on)) b.Shadow = on;
            else if (Argb.TryParse(Str(sv), out var sc)) b.ShadowColor = sc;
        }
        if (o["highlight"] is JsonObject hl)
        {
            b.HighlightStamp = Str(hl["stamp"]);
            if (b.HighlightStamp != null && !_stamps.ContainsKey(b.HighlightStamp)) Err("body.highlight.stamp", $"找不到 stamp「{b.HighlightStamp}」");
            b.HighlightX = Num(hl["x"], b.HighlightX, "body.highlight.x");
            b.HighlightY = Num(hl["y"], b.HighlightY, "body.highlight.y");
        }
        if (o["jiggle"] is JsonObject jg)
        {
            b.JiggleFreq = Num(jg["freq"], b.JiggleFreq, "body.jiggle.freq");
            b.JiggleDamping = Num(jg["damping"], b.JiggleDamping, "body.jiggle.damping");
        }
        if (o["sway"] is JsonObject sw)
        {
            b.SwayFreq = Num(sw["freq"], b.SwayFreq, "body.sway.freq");
            b.SwayDamping = Num(sw["damping"], b.SwayDamping, "body.sway.damping");
        }
        return b;
    }

    private FaceDef ParseFace()
    {
        var f = new FaceDef();
        if (_json["face"] is not JsonObject o) return f;
        f.Y = Num(o["y"], f.Y, "face.y");
        f.EyeSpacing = (int)Num(o["eyeSpacing"], f.EyeSpacing, "face.eyeSpacing");
        f.MouthY = (int)Num(o["mouthY"], f.MouthY, "face.mouthY");
        f.Shift = (int)Num(o["shift"], f.Shift, "face.shift");
        f.DefaultEyes = Str(o["defaultEyes"]) ?? f.DefaultEyes;
        f.DefaultMouth = Str(o["defaultMouth"]) ?? f.DefaultMouth;
        if (o["eyes"] is JsonObject eyes)
            foreach (var (name, v) in eyes)
            {
                string path = $"face.eyes.{name}";
                if (v is JsonArray pair && pair.Count == 2)
                {
                    var l = StampRef(pair[0], path + "[0]");
                    var r = StampRef(pair[1], path + "[1]");
                    if (l != null && r != null) f.Eyes[name] = (l, r);
                }
                else if (StampRef(v, path) is { } s) f.Eyes[name] = (s, s);
            }
        if (o["mouths"] is JsonObject mouths)
            foreach (var (name, v) in mouths)
            {
                if (Str(v) == "none") continue;
                if (StampRef(v, $"face.mouths.{name}") is { } s) f.Mouths[name] = s;
            }
        if (o["blush"] is JsonObject bl)
        {
            f.Blush = StampRef(bl["stamp"], "face.blush.stamp");
            f.BlushDx = (int)Num(bl["dx"], f.BlushDx, "face.blush.dx");
            f.BlushDy = (int)Num(bl["dy"], f.BlushDy, "face.blush.dy");
            f.BlushAlways = Bool(bl["always"], false);
        }
        if (o["autoBlink"] is JsonValue abv && abv.TryGetValue<bool>(out var ab)) f.AutoBlink = ab;
        else if (o["autoBlink"] is JsonObject abo)
        {
            f.AutoBlink = true;
            f.BlinkInterval = Range(abo["interval"], f.BlinkInterval, "face.autoBlink.interval");
            f.DoubleBlinkChance = Num(abo["double"], f.DoubleBlinkChance, "face.autoBlink.double");
        }
        return f;
    }

    private List<PatternDef> ParsePatterns()
    {
        var list = new List<PatternDef>();
        if (_json["patterns"] is not JsonArray arr) return list;
        for (int i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject o) continue;
            var st = StampRef(o["stamp"], $"patterns[{i}].stamp");
            if (st == null) continue;
            list.Add(new PatternDef { Stamp = st, X = Num(o["x"], 0, $"patterns[{i}].x"), Y = Num(o["y"], 0.5, $"patterns[{i}].y") });
        }
        return list;
    }

    private InnerDef? ParseInner()
    {
        if (_json["inner"] is not JsonObject o) return null;
        var stamps = new List<Stamp>();
        if (o["stamps"] is JsonArray arr)
            for (int i = 0; i < arr.Count; i++)
                if (StampRef(arr[i], $"inner.stamps[{i}]") is { } s) stamps.Add(s);
        if (stamps.Count == 0) return null;
        return new InnerDef
        {
            Stamps = stamps.ToArray(),
            Count = (int)Num(o["count"], 3, "inner.count"),
            Motion = Str(o["motion"]) ?? "rise",
            Speed = Num(o["speed"], 5, "inner.speed"),
            FrameTime = Num(o["frameTime"], 0.25, "inner.frameTime"),
        };
    }

    private List<AccessoryDef> ParseAccessories()
    {
        var list = new List<AccessoryDef>();
        if (_json["accessories"] is not JsonArray arr) return list;
        for (int i = 0; i < arr.Count; i++)
        {
            string path = $"accessories[{i}]";
            if (arr[i] is not JsonObject o) { Err(path, "必須是物件"); continue; }
            var a = new AccessoryDef
            {
                Id = Str(o["id"]) ?? $"acc{i}",
                Anchor = Str(o["anchor"]) ?? "top",
                Layer = Str(o["layer"]) ?? "front",
                FlipWithFacing = Bool(o["flipWithFacing"], false),
                Alpha = Num(o["alpha"], 1, path + ".alpha"),
            };
            (a.X, a.Y) = Pair(o["offset"], (0, 0), path + ".offset");
            if (o["stamps"] is JsonObject so)
            {
                foreach (var (variant, sv) in so)
                    if (StampRef(sv, $"{path}.stamps.{variant}") is { } st) a.Stamps[variant] = st;
            }
            else if (StampRef(o["stamp"], path + ".stamp") is { } single) a.Stamps["center"] = single;
            if (!a.Stamps.ContainsKey("center")) Err(path + ".stamps", "必須有 \"center\" 變體");
            if (o["spring"] is JsonObject sp)
            {
                a.Stiffness = Num(sp["stiffness"], a.Stiffness, path + ".spring.stiffness");
                a.Damping = Num(sp["damping"], a.Damping, path + ".spring.damping");
                a.MaxOffset = Num(sp["max"], a.MaxOffset, path + ".spring.max");
                a.TiltThreshold = Num(sp["tilt"], a.TiltThreshold, path + ".spring.tilt");
            }
            if (o["orbit"] is JsonObject ob)
            {
                a.OrbitRadiusX = Num(ob["rx"], 14, path + ".orbit.rx");
                a.OrbitRadiusY = Num(ob["ry"], 4, path + ".orbit.ry");
                a.OrbitSpeed = Num(ob["speed"], 0.3, path + ".orbit.speed");
            }
            list.Add(a);
        }
        return list;
    }

    private Dictionary<string, EffectDef> ParseEffects()
    {
        var dict = new Dictionary<string, EffectDef>(StringComparer.Ordinal);
        if (_json["effects"] is not JsonObject o) return dict;
        foreach (var (name, v) in o)
        {
            string path = $"effects.{name}";
            if (v is not JsonObject e) { Err(path, "必須是物件"); continue; }
            var frames = new List<Stamp>();
            if (e["frames"] is JsonArray fa)
                for (int i = 0; i < fa.Count; i++)
                    if (StampRef(fa[i], $"{path}.frames[{i}]") is { } s) frames.Add(s);
            if (frames.Count == 0) { Err(path + ".frames", "至少需要一個 stamp"); continue; }
            var fx = new EffectDef
            {
                Name = name,
                Frames = frames.ToArray(),
                FrameTime = Num(e["frameTime"], 0, path + ".frameTime"),
                Life = Range(e["life"], new Range2(0.6, 0.6), path + ".life"),
                Anchor = Str(e["anchor"]) ?? "top",
                Gravity = Num(e["gravity"], 0, path + ".gravity"),
                Count = (int)Num(e["count"], 1, path + ".count"),
                World = Bool(e["world"], false),
                Back = Str(e["layer"]) == "back",
                BlinkOut = Bool(e["blinkOut"], true),
                FollowFacing = Bool(e["followFacing"], true),
                Mirror = Bool(e["mirror"], false),
            };
            (fx.OffsetX, fx.OffsetY) = Pair(e["offset"], (0, 0), path + ".offset");
            (fx.SpreadX, fx.SpreadY) = Pair(e["spread"], (0, 0), path + ".spread");
            (fx.VelX, fx.VelY) = Pair(e["vel"], (0, 0), path + ".vel");
            (fx.VelSpreadX, fx.VelSpreadY) = Pair(e["velSpread"], (0, 0), path + ".velSpread");
            if (e["sway"] is JsonArray sw && sw.Count == 2)
            {
                fx.SwayAmp = Num(sw[0], 0, path + ".sway[0]");
                fx.SwayFreq = Num(sw[1], 1, path + ".sway[1]");
            }
            dict[name] = fx;
        }
        return dict;
    }

    private List<AmbientDef> ParseAmbient()
    {
        var list = new List<AmbientDef>();
        if (_json["ambient"] is not JsonArray arr) return list;
        for (int i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject o) continue;
            var a = new AmbientDef
            {
                Fx = Str(o["fx"]) ?? "",
                Every = Range(o["every"], new Range2(1, 2), $"ambient[{i}].every"),
                WhileSleeping = Bool(o["whileSleeping"], true),
            };
            if (o["clips"] is JsonArray ca)
                foreach (var c in ca)
                    if (Str(c) is { } s) a.Clips.Add(s);
            list.Add(a);
        }
        return list;
    }

    private MovementDef ParseMovement()
    {
        var m = new MovementDef();
        if (_json["movement"] is not JsonObject o) return m;
        var mode = Str(o["mode"]);
        if (mode != null)
        {
            m.Mode = mode switch
            {
                "hop" => MoveMode.Hop,
                "slide" => MoveMode.Slide,
                "float" => MoveMode.Float,
                _ => MoveMode.Hop,
            };
            if (mode is not ("hop" or "slide" or "float")) Err("movement.mode", "必須是 hop / slide / float");
        }
        m.Speed = Num(o["speed"], m.Speed, "movement.speed");
        m.Accel = Num(o["accel"], m.Accel, "movement.accel");
        m.Gravity = Num(o["gravity"], m.Gravity, "movement.gravity");
        m.JumpClearance = Num(o["jumpClearance"], m.JumpClearance, "movement.jumpClearance");
        m.MaxRise = Num(o["maxRise"], m.MaxRise, "movement.maxRise");
        m.SuperRise = Num(o["superRise"], m.SuperRise, "movement.superRise");
        m.MaxJumpDistance = Num(o["maxJumpDistance"], m.MaxJumpDistance, "movement.maxJumpDistance");
        m.FloatHeight = Range(o["floatHeight"], m.FloatHeight, "movement.floatHeight");
        m.Bounciness = Num(o["bounciness"], m.Bounciness, "movement.bounciness");
        m.Weight = Num(o["weight"], m.Weight, "movement.weight");
        m.ClimbSpeed = Num(o["climbSpeed"], m.ClimbSpeed, "movement.climbSpeed");
        if (m.ClimbSpeed < 0) Err("movement.climbSpeed", "不能是負數");
        return m;
    }

    private Dictionary<string, Clip> ParseAnimations()
    {
        var dict = new Dictionary<string, Clip>(StringComparer.Ordinal);
        if (_json["animations"] is not JsonObject o) return dict;
        foreach (var (name, v) in o)
        {
            string path = $"animations.{name}";
            if (v is not JsonObject a) { Err(path, "必須是物件"); continue; }
            double length = Num(a["length"], 1, path + ".length");
            if (length <= 0) { Err(path + ".length", "必須大於 0"); length = 1; }
            var tracks = new Dictionary<string, Track>(StringComparer.Ordinal);
            if (a["tracks"] is JsonObject to)
                foreach (var (ch, tv) in to)
                {
                    string tpath = $"{path}.tracks.{ch}";
                    bool discrete = DiscreteChannels.Contains(ch) || ch.StartsWith("acc.", StringComparison.Ordinal);
                    if (!discrete && !NumericChannels.Contains(ch))
                        Warn(tpath, "未知的通道名稱（會被忽略）。可用：" + string.Join(", ", NumericChannels.Concat(DiscreteChannels)) + ", acc.<配件id>");
                    if (tv is not JsonArray keys) { Err(tpath, "必須是關鍵影格陣列 [[時間, 值, \"緩動\"], ...]"); continue; }
                    var list = new List<Keyframe>();
                    double prevT = double.NegativeInfinity;
                    for (int i = 0; i < keys.Count; i++)
                    {
                        string kpath = $"{tpath}[{i}]";
                        if (keys[i] is not JsonArray k || k.Count < 2) { Err(kpath, "格式應為 [時間, 值] 或 [時間, 值, \"緩動\"]"); continue; }
                        var kf = new Keyframe { T = Num(k[0], 0, kpath + "[0]") };
                        if (kf.T < prevT) Err(kpath, "時間必須由小到大排列");
                        if (kf.T > length + 1e-6) Warn(kpath, $"時間 {kf.T} 超過動畫長度 {length}");
                        prevT = kf.T;
                        if (discrete)
                        {
                            kf.Str = Str(k[1]) ?? k[1]?.ToJsonString();
                            kf.Ease = Ease.Step;
                        }
                        else
                        {
                            kf.Num = Num(k[1], 0, kpath + "[1]");
                            var ease = k.Count > 2 ? Str(k[2]) : null;
                            if (ease != null && !Easing.IsKnown(ease)) Warn(kpath + "[2]", $"未知的緩動「{ease}」，可用：linear, step, in, out, inout, sine, back");
                            kf.Ease = Easing.Parse(ease);
                        }
                        list.Add(kf);
                    }
                    tracks[ch] = new Track(ch, discrete, list.ToArray());
                }
            var events = new List<ClipEvent>();
            if (a["events"] is JsonArray ea)
                for (int i = 0; i < ea.Count; i++)
                {
                    if (ea[i] is not JsonObject eo) { Err($"{path}.events[{i}]", "必須是物件 { t, fx, jiggle }"); continue; }
                    events.Add(new ClipEvent
                    {
                        T = Num(eo["t"], 0, $"{path}.events[{i}].t"),
                        Fx = Str(eo["fx"]),
                        Jiggle = Num(eo["jiggle"], 0, $"{path}.events[{i}].jiggle"),
                        Sway = Num(eo["sway"], 0, $"{path}.events[{i}].sway"),
                    });
                }
            dict[name] = new Clip
            {
                Name = name,
                Length = length,
                Loop = Bool(a["loop"], false),
                Fps = Num(a["fps"], 0, path + ".fps"),
                Next = Str(a["next"]),
                Rate = Math.Max(0.05, Num(a["rate"], 1, path + ".rate")),
                Tracks = tracks,
                Events = events.OrderBy(e => e.T).ToArray(),
            };
        }
        return dict;
    }

    private List<BehaviorConfig> ParseBrain()
    {
        var list = new List<BehaviorConfig>();
        if (_json["brain"] is not JsonObject o) return list;
        foreach (var (name, v) in o)
        {
            if (v is not JsonObject bo) { Err($"brain.{name}", "必須是物件 { weight, ... }"); continue; }
            list.Add(new BehaviorConfig
            {
                Name = name,
                Weight = Num(bo["weight"], 1, $"brain.{name}.weight"),
                Params = bo,
            });
        }
        return list;
    }

    // ───────── 交叉檢查 ─────────

    public static readonly string[] CoreClips = { "idle", "walk", "jump_prep", "jump_up", "jump_fall", "land", "fall", "drag", "sleep" };

    private void Validate(PetDefinition def)
    {
        foreach (var (name, clip) in def.Animations)
        {
            foreach (var (ch, track) in clip.Tracks)
            {
                for (int i = 0; i < track.Keys.Length; i++)
                {
                    var s = track.Keys[i].Str;
                    if (s == null) continue;
                    string kpath = $"animations.{name}.tracks.{ch}[{i}][1]";
                    if (ch == "eyes" && !def.Face.Eyes.ContainsKey(s)) Err(kpath, $"face.eyes 中沒有表情「{s}」");
                    if (ch == "mouth" && s != "none" && !def.Face.Mouths.ContainsKey(s)) Err(kpath, $"face.mouths 中沒有嘴型「{s}」");
                    if (ch.StartsWith("acc.", StringComparison.Ordinal))
                    {
                        var acc = def.Accessories.FirstOrDefault(a => a.Id == ch[4..]);
                        if (acc == null) Warn(kpath, $"沒有 id 為「{ch[4..]}」的配件");
                        else if (s != "auto" && s != "hidden" && !acc.Stamps.ContainsKey(s)) Err(kpath, $"配件「{acc.Id}」沒有變體「{s}」");
                    }
                }
            }
            for (int i = 0; i < clip.Events.Length; i++)
                if (clip.Events[i].Fx is { } fx && !def.Effects.ContainsKey(fx))
                    Err($"animations.{name}.events[{i}].fx", $"effects 中沒有特效「{fx}」");
            if (clip.Next != null && !def.Animations.ContainsKey(clip.Next))
                Err($"animations.{name}.next", $"找不到動畫「{clip.Next}」");
        }
        for (int i = 0; i < def.Ambient.Count; i++)
            if (!def.Effects.ContainsKey(def.Ambient[i].Fx)) Err($"ambient[{i}].fx", $"effects 中沒有特效「{def.Ambient[i].Fx}」");
        if (!def.Face.Eyes.ContainsKey(def.Face.DefaultEyes)) Err("face.defaultEyes", $"face.eyes 中沒有「{def.Face.DefaultEyes}」");
        if (def.Face.Mouths.Count > 0 && !def.Face.Mouths.ContainsKey(def.Face.DefaultMouth) && def.Face.DefaultMouth != "none")
            Err("face.defaultMouth", $"face.mouths 中沒有「{def.Face.DefaultMouth}」");
        if (!def.Abstract)
        {
            foreach (var c in CoreClips)
                if (!def.Animations.ContainsKey(c)) Err("animations", $"缺少必要動畫「{c}」");
            foreach (var b in def.Brain)
                if (!Simulation.BehaviorRegistry.Exists(b.Name)) Err($"brain.{b.Name}", "未知的行為。可用：" + string.Join(", ", Simulation.BehaviorRegistry.Names));
            if (def.Body.Width <= 2 || def.Body.Height <= 2) Err("body", "身體太小");
            if (def.Body.Width > def.Canvas.Width - 2) Warn("body.width", "身體比畫布還寬，邊緣會被裁掉");
        }
    }
}

using System.Globalization;
using System.Text.Json.Nodes;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Editing;

/// <summary>裝飾的種類。</summary>
public enum DecorationKind
{
    /// <summary>身上的花紋（一個品種的整組花紋）。</summary>
    Pattern,
    /// <summary>身體裡的東西（泡泡、星星）：一隻寵物只能有一種。</summary>
    Inner,
    /// <summary>配件（頭上的嫩芽、冰晶、繞著轉的星星…）。</summary>
    Accessory,
    /// <summary>平常會自己冒出來的特效（火星、雪花…）。</summary>
    Ambient,
}

/// <summary>裝飾的一個可調參數（工作室裡的滑桿）。</summary>
public sealed record DecorationParam(string Id, string Label, double Min, double Max, bool Integer = false, string Help = "");

/// <summary>
/// 可以加到任何寵物身上的一個裝飾，來自某個品種（見 <see cref="Decorations.Catalog"/>）。
/// 加上去時，需要的像素圖、特效、顏色會自動複製過去；調色盤字元衝突時自動換一個沒用到的字元。
/// 是否「已經有了」是比對像素圖的形狀，所以換了顏色、改了名字也認得出來。
/// </summary>
public sealed class Decoration
{
    internal Decoration(DecorationKind kind, string id, string label, string sourceId, string sourceName,
        JsonObject source, JsonNode item, string[] signatures, DecorationParam[] parameters)
    {
        Kind = kind;
        Id = id;
        Label = label;
        SourceId = sourceId;
        SourceName = sourceName;
        Source = source;
        Item = item;
        Signatures = signatures;
        Params = parameters;
    }

    /// <summary>例如 magma.pattern、bobo.inner、spark.acc.bolt、magma.ambient.ember。</summary>
    public string Id { get; }
    public DecorationKind Kind { get; }
    /// <summary>裝飾本身的名稱（閃電、雪花；花紋是「熔熔的花紋」）。</summary>
    public string Label { get; }
    public string SourceId { get; }
    public string SourceName { get; }
    /// <summary>顯示用：「閃電（霹霹）」。</summary>
    public string Title => Kind == DecorationKind.Pattern ? Label : $"{Label}（{SourceName}）";
    public IReadOnlyList<DecorationParam> Params { get; }

    /// <summary>來源寵物套用繼承後的 JSON。</summary>
    internal JsonObject Source { get; }
    /// <summary>花紋：patterns 陣列；身體裡的東西：inner 物件；配件：一個 accessories 元素；特效：一個 ambient 元素。</summary>
    internal JsonNode Item { get; }
    /// <summary>用來辨認的特徵（花紋每一個一筆，其他一筆）。</summary>
    internal string[] Signatures { get; }

    public override string ToString() => $"{Id}（{Title}）";

    // ───────── 狀態 ─────────

    /// <summary>這隻寵物身上有這個裝飾。</summary>
    public bool IsOn(PetDraft d)
    {
        var eff = d.Effective;
        return Kind switch
        {
            DecorationKind.Pattern => Signatures.All(new HashSet<string>(DecoJson.Patterns(eff).Select(p => DecoJson.PatternSig(eff, p))).Contains),
            DecorationKind.Inner => eff["inner"] is JsonObject inner && DecoJson.InnerSig(eff, inner) == Signatures[0],
            DecorationKind.Accessory => IndexIn(eff) >= 0,
            DecorationKind.Ambient => IndexIn(eff) >= 0,
            _ => false,
        };
    }

    /// <summary>加上或拿掉。</summary>
    public void SetOn(PetDraft d, bool on)
    {
        if (on == IsOn(d)) return;
        if (on) Add(d);
        else Remove(d);
    }

    /// <summary>配件、特效在這隻寵物陣列裡的位置（沒有 = -1）。</summary>
    private int IndexIn(JsonObject eff)
    {
        if (Kind == DecorationKind.Accessory)
        {
            var list = DecoJson.Array(eff, "accessories");
            for (int i = 0; i < list.Count; i++)
                if (list[i] is JsonObject o && DecoJson.AccessorySig(eff, o) == Signatures[0]) return i;
        }
        else if (Kind == DecorationKind.Ambient)
        {
            var list = DecoJson.Array(eff, "ambient");
            for (int i = 0; i < list.Count; i++)
                if (list[i] is JsonObject o && DecoJson.AmbientSig(eff, o) == Signatures[0]) return i;
        }
        return -1;
    }

    // ───────── 加上 ─────────

    public void Add(PetDraft d)
    {
        if (IsOn(d)) return;
        var eff = d.Effective;
        var copy = new DecorationCopier(Source, eff, SourceId);
        switch (Kind)
        {
            case DecorationKind.Pattern:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "patterns").DeepClone();
                var have = new HashSet<string>(DecoJson.Patterns(eff).Select(p => DecoJson.PatternSig(eff, p)));
                foreach (var p in ((JsonArray)Item).OfType<JsonObject>())
                {
                    if (!have.Add(DecoJson.PatternSig(Source, p))) continue;
                    var n = (JsonObject)p.DeepClone();
                    n["stamp"] = copy.Stamp(DecoJson.Str(p["stamp"])!);
                    arr.Add(n);
                }
                d.Batch(() =>
                {
                    copy.WriteTo(d);
                    d.Set("patterns", arr);
                });
                break;
            }
            case DecorationKind.Inner:
            {
                var src = (JsonObject)Item;
                var stamps = new JsonArray();
                foreach (var s in DecoJson.Array(src, "stamps"))
                    if (DecoJson.Str(s) is { } name) stamps.Add(copy.Stamp(name));
                // 每個欄位都寫出來，才不會和原本的「身體裡的東西」混在一起
                var inner = new JsonObject
                {
                    ["label"] = Label,
                    ["stamps"] = stamps,
                    ["count"] = DecoJson.Num(src["count"], 3),
                    ["motion"] = DecoJson.Str(src["motion"]) ?? "rise",
                    ["speed"] = DecoJson.Num(src["speed"], 5),
                    ["frameTime"] = DecoJson.Num(src["frameTime"], 0.25),
                };
                if (d.GetInherited("inner") is JsonObject parentInner && parentInner.Any(kv => !inner.ContainsKey(kv.Key)))
                    inner[JsonMerge.ReplaceMarker] = true;
                // 一隻寵物只能有一種：原本的像素圖沒用到了就清掉
                var old = eff["inner"] is JsonObject o
                    ? DecoJson.Array(o, "stamps").Select(DecoJson.Str).OfType<string>().ToList()
                    : new List<string>();
                d.Batch(() =>
                {
                    copy.WriteTo(d);
                    d.Set("inner", inner);
                });
                DecoJson.CollectGarbage(d, Array.Empty<string>(), old);
                break;
            }
            case DecorationKind.Accessory:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "accessories").DeepClone();
                var acc = (JsonObject)Item.DeepClone();
                if (acc["stamps"] is JsonObject variants)
                {
                    foreach (var (variant, v) in variants.ToList())
                        if (DecoJson.Str(v) is { } name) variants[variant] = copy.Stamp(name);
                }
                else if (DecoJson.Str(acc["stamp"]) is { } single) acc["stamp"] = copy.Stamp(single);
                var ids = new HashSet<string>(arr.OfType<JsonObject>().Select(a => DecoJson.Str(a["id"]) ?? ""));
                string id = DecoJson.Str(acc["id"]) ?? "acc";
                if (ids.Contains(id)) id = DecoJson.Unique($"{SourceId}_{id}", ids.Contains);
                acc["id"] = id;
                arr.Add(acc);
                d.Batch(() =>
                {
                    copy.WriteTo(d);
                    d.Set("accessories", arr);
                    // 之前拿掉時關掉的動畫通道（acc.<id>）恢復成繼承
                    if (DecoJson.HasNullAccTracks(d.Own, id)) d.Edit(own => DecoJson.RemoveNullAccTracks(own, id));
                });
                break;
            }
            case DecorationKind.Ambient:
            {
                var arr = (JsonArray)DecoJson.Array(eff, "ambient").DeepClone();
                var entry = (JsonObject)Item.DeepClone();
                entry["fx"] = copy.Effect(DecoJson.Str(entry["fx"])!);
                arr.Add(entry);
                d.Batch(() =>
                {
                    copy.WriteTo(d);
                    d.Set("ambient", arr);
                });
                break;
            }
        }
    }

    // ───────── 拿掉 ─────────

    public void Remove(PetDraft d)
    {
        var eff = d.Effective;
        var stamps = new List<string>();
        var effects = new List<string>();
        switch (Kind)
        {
            case DecorationKind.Pattern:
            {
                var mine = new HashSet<string>(Signatures);
                var keep = new JsonArray();
                foreach (var p in DecoJson.Patterns(eff))
                {
                    if (mine.Contains(DecoJson.PatternSig(eff, p))) stamps.Add(DecoJson.Str(p["stamp"]) ?? "");
                    else keep.Add(p.DeepClone());
                }
                if (stamps.Count == 0) return;
                DecoJson.SetList(d, "patterns", keep);
                break;
            }
            case DecorationKind.Inner:
            {
                if (!IsOn(d)) return;
                stamps.AddRange(DecoJson.Array((JsonObject)eff["inner"]!, "stamps").Select(DecoJson.Str).OfType<string>());
                if (d.GetInherited("inner") is JsonObject) d.Set("inner", null);
                else d.Reset("inner");
                break;
            }
            case DecorationKind.Accessory:
            {
                var keep = new JsonArray();
                var removedIds = new List<string>();
                foreach (var n in DecoJson.Array(eff, "accessories"))
                {
                    if (n is JsonObject a && DecoJson.AccessorySig(eff, a) == Signatures[0])
                    {
                        removedIds.Add(DecoJson.Str(a["id"]) ?? "");
                        stamps.AddRange(DecoJson.AccessoryStamps(a));
                    }
                    else keep.Add(n?.DeepClone());
                }
                if (removedIds.Count == 0) return;
                d.Batch(() =>
                {
                    DecoJson.SetList(d, "accessories", keep);
                    // 動畫裡控制這個配件的通道（acc.<id>）也關掉，不然會出現「沒有這個配件」的警告
                    foreach (var id in removedIds) DecoJson.DisableAccTracks(d, eff, id);
                });
                break;
            }
            case DecorationKind.Ambient:
            {
                var keep = new JsonArray();
                foreach (var n in DecoJson.Array(eff, "ambient"))
                {
                    if (n is JsonObject a && DecoJson.AmbientSig(eff, a) == Signatures[0]) effects.Add(DecoJson.Str(a["fx"]) ?? "");
                    else keep.Add(n?.DeepClone());
                }
                if (effects.Count == 0) return;
                DecoJson.SetList(d, "ambient", keep);
                break;
            }
        }
        DecoJson.CollectGarbage(d, effects, stamps);
    }

    // ───────── 參數 ─────────

    /// <summary>目前的值；這隻寵物沒有這個裝飾時是 null。</summary>
    public double? Get(PetDraft d, string param)
    {
        var eff = d.Effective;
        switch (Kind)
        {
            case DecorationKind.Inner when IsOn(d):
            {
                var inner = (JsonObject)eff["inner"]!;
                return param switch
                {
                    "count" => DecoJson.Num(inner["count"], 3),
                    "speed" => DecoJson.Num(inner["speed"], 5),
                    "frameTime" => DecoJson.Num(inner["frameTime"], 0.25),
                    _ => null,
                };
            }
            case DecorationKind.Accessory:
            {
                int i = IndexIn(eff);
                if (i < 0 || DecoJson.Array(eff, "accessories")[i] is not JsonObject a) return null;
                var (ox, oy) = DecoJson.Pair(a["offset"]);
                return param switch
                {
                    "x" => ox,
                    "height" => -oy,
                    "orbitWidth" => DecoJson.Num(a["orbit"]?["rx"], 14),
                    "orbitSpeed" => DecoJson.Num(a["orbit"]?["speed"], 0.3),
                    _ => null,
                };
            }
            case DecorationKind.Ambient:
            {
                int i = IndexIn(eff);
                if (i < 0 || DecoJson.Array(eff, "ambient")[i] is not JsonObject a) return null;
                return param switch
                {
                    "every" => Math.Round((DecoJson.Every(a).Min + DecoJson.Every(a).Max) / 2, 3),
                    "count" => DecoJson.Num((eff["effects"] as JsonObject)?[DecoJson.Str(a["fx"]) ?? ""]?["count"], 1),
                    _ => null,
                };
            }
        }
        return null;
    }

    public void Set(PetDraft d, string param, double value)
    {
        var p = Params.FirstOrDefault(x => x.Id == param) ?? throw new ArgumentException($"「{Title}」沒有參數「{param}」", nameof(param));
        value = Math.Clamp(value, p.Min, p.Max);
        value = p.Integer ? Math.Round(value) : Math.Round(value, 3);
        var eff = d.Effective;
        switch (Kind)
        {
            case DecorationKind.Inner when IsOn(d):
                d.SetNumber("inner." + param, value);
                break;
            case DecorationKind.Accessory:
            {
                int i = IndexIn(eff);
                if (i < 0) return;
                var arr = (JsonArray)DecoJson.Array(eff, "accessories").DeepClone();
                var a = (JsonObject)arr[i]!;
                var (ox, oy) = DecoJson.Pair(a["offset"]);
                switch (param)
                {
                    case "x": a["offset"] = new JsonArray(value, oy); break;
                    case "height": a["offset"] = new JsonArray(ox, -value); break;
                    case "orbitWidth" or "orbitSpeed":
                        if (a["orbit"] is not JsonObject orbit) return;
                        if (param == "orbitWidth")
                        {
                            // 保持原本的橢圓比例
                            double rx = DecoJson.Num(orbit["rx"], 14), ry = DecoJson.Num(orbit["ry"], 4);
                            orbit["rx"] = value;
                            orbit["ry"] = Math.Round(rx > 0 ? ry * value / rx : ry, 2);
                        }
                        else orbit["speed"] = value;
                        break;
                }
                d.Set("accessories", arr);
                break;
            }
            case DecorationKind.Ambient:
            {
                int i = IndexIn(eff);
                if (i < 0) return;
                var entry = (JsonObject)DecoJson.Array(eff, "ambient")[i]!;
                if (param == "count")
                {
                    d.SetNumber($"effects.{DecoJson.Str(entry["fx"])}.count", value);
                    return;
                }
                // 平均間隔：保持原本「最短 : 最長」的比例
                var every = DecoJson.Every(entry);
                double ratio = every.Min > 0 ? every.Max / every.Min : 1;
                double min = 2 * value / (1 + ratio);
                var arr = (JsonArray)DecoJson.Array(eff, "ambient").DeepClone();
                ((JsonObject)arr[i]!)["every"] = new JsonArray(Math.Round(min, 2), Math.Round(min * ratio, 2));
                d.Set("ambient", arr);
                break;
            }
        }
    }
}

/// <summary>裝飾目錄：從所有品種收集可以混搭的裝飾。</summary>
public static class Decorations
{
    /// <summary>
    /// 所有可以加的裝飾。內建品種排在前面；同樣的裝飾（例如從霹霹做出來的寵物也有閃電）只列一次。
    /// </summary>
    public static IReadOnlyList<Decoration> Catalog(PetLibrary lib)
    {
        var list = new List<Decoration>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var def in lib.Playable.OrderBy(p => DirectoryRank(lib, p.Id)).ThenBy(p => p.Id, StringComparer.Ordinal))
        {
            var json = lib.ResolvedJson(def.Id);
            if (json != null) Collect(def.Id, def.Name, json, list, seen);
        }
        return list;
    }

    /// <summary>從一隻寵物（套用繼承後的 JSON）收集裝飾。</summary>
    public static List<Decoration> From(string id, string name, JsonObject json)
    {
        var list = new List<Decoration>();
        Collect(id, name, json, list, new HashSet<string>(StringComparer.Ordinal));
        return list;
    }

    private static void Collect(string id, string name, JsonObject json, List<Decoration> list, HashSet<string> seen)
    {
        var patterns = DecoJson.Patterns(json).ToList();
        if (patterns.Count > 0)
        {
            var sigs = patterns.Select(p => DecoJson.PatternSig(json, p)).ToArray();
            if (seen.Add("pattern:" + string.Join("|", sigs.OrderBy(s => s, StringComparer.Ordinal))))
                list.Add(new Decoration(DecorationKind.Pattern, $"{id}.pattern", $"{name}的花紋", id, name, json,
                    new JsonArray(patterns.Select(p => (JsonNode)p.DeepClone()).ToArray()), sigs, Array.Empty<DecorationParam>()));
        }

        if (json["inner"] is JsonObject inner && DecoJson.Array(inner, "stamps").Count > 0)
        {
            var sig = DecoJson.InnerSig(json, inner);
            if (seen.Add(sig))
            {
                bool twinkle = DecoJson.Str(inner["motion"]) == "twinkle";
                var ps = new List<DecorationParam> { new("count", "數量", 1, 12, true, "身體裡同時有幾個。") };
                ps.Add(twinkle
                    ? new("frameTime", "閃爍間隔（秒）", 0.06, 0.8, false, "越小閃得越快。")
                    : new("speed", "上升速度", 1, 20, false, "每秒往上冒幾個像素。"));
                list.Add(new Decoration(DecorationKind.Inner, $"{id}.inner", DecoJson.Str(inner["label"]) ?? "身體裡的小東西",
                    id, name, json, inner.DeepClone(), new[] { sig }, ps.ToArray()));
            }
        }

        foreach (var acc in DecoJson.Array(json, "accessories").OfType<JsonObject>())
        {
            var sig = DecoJson.AccessorySig(json, acc);
            if (!seen.Add(sig)) continue;
            string accId = DecoJson.Str(acc["id"]) ?? "acc";
            var ps = new List<DecorationParam>
            {
                new("x", "左右位置", -14, 14, true, "往右是正數（面向右邊時）。"),
                new("height", "高低", -10, 10, true, "越大越高。"),
            };
            if (acc["orbit"] is JsonObject)
            {
                ps.Add(new("orbitWidth", "繞圈大小", 4, 26, true, "繞著身體轉的圈有多寬。"));
                ps.Add(new("orbitSpeed", "繞圈速度", 0.05, 1.2, false, "每秒繞幾圈。"));
            }
            list.Add(new Decoration(DecorationKind.Accessory, $"{id}.acc.{accId}", DecoJson.Str(acc["label"]) ?? accId,
                id, name, json, acc.DeepClone(), new[] { sig }, ps.ToArray()));
        }

        foreach (var entry in DecoJson.Array(json, "ambient").OfType<JsonObject>())
        {
            var fx = DecoJson.Str(entry["fx"]);
            if (fx == null || (json["effects"] as JsonObject)?[fx] is not JsonObject effect) continue;
            var sig = DecoJson.AmbientSig(json, entry);
            if (!seen.Add(sig)) continue;
            list.Add(new Decoration(DecorationKind.Ambient, $"{id}.ambient.{fx}", DecoJson.Str(effect["label"]) ?? fx,
                id, name, json, entry.DeepClone(), new[] { sig }, new DecorationParam[]
                {
                    new("every", "多久冒一次（秒）", 0.2, 20, false, "平均幾秒冒一次（會在這附近隨機）。"),
                    new("count", "一次冒幾個", 1, 6, true),
                }));
        }
    }

    /// <summary>這隻寵物目前「身體裡的東西」是目錄中的哪一個（沒有、或不在目錄裡 = null）。</summary>
    public static Decoration? CurrentInner(PetDraft d, IEnumerable<Decoration> catalog)
        => catalog.FirstOrDefault(x => x.Kind == DecorationKind.Inner && x.IsOn(d));

    /// <summary>拿掉「身體裡的東西」（不管是哪一種）。</summary>
    public static void RemoveInner(PetDraft d)
    {
        if (d.Effective["inner"] is not JsonObject inner) return;
        var stamps = DecoJson.Array(inner, "stamps").Select(DecoJson.Str).OfType<string>().ToList();
        if (d.GetInherited("inner") is JsonObject) d.Set("inner", null);
        else d.Reset("inner");
        DecoJson.CollectGarbage(d, Array.Empty<string>(), stamps);
    }

    /// <summary>換成另一種「身體裡的東西」（null = 拿掉）。</summary>
    public static void SetInner(PetDraft d, Decoration? inner)
    {
        if (inner != null && inner.Kind != DecorationKind.Inner) throw new ArgumentException("不是「身體裡的東西」", nameof(inner));
        if (inner == null) RemoveInner(d);
        else inner.Add(d);
    }

    private static int DirectoryRank(PetLibrary lib, string id)
    {
        var dir = lib.SourceDirectory(id);
        if (dir == null) return int.MaxValue;
        var parent = Path.GetFullPath(Path.GetDirectoryName(dir) ?? dir).TrimEnd('/', '\\');
        for (int i = 0; i < lib.Directories.Count; i++)
            if (string.Equals(Path.GetFullPath(lib.Directories[i]).TrimEnd('/', '\\'), parent, StringComparison.OrdinalIgnoreCase)) return i;
        return lib.Directories.Count;
    }
}

/// <summary>
/// 把來源寵物的像素圖、特效、顏色複製到目標寵物。
/// 外框與身體的色階（K k 1～5）不複製：裝飾會自動配合新身體的顏色。
/// 其他字元：目標有同樣顏色就共用，沒有就新增；同一個字元在目標是別的顏色時，換一個沒用到的字元。
/// </summary>
internal sealed class DecorationCopier
{
    /// <summary>跟著身體顏色走的字元。</summary>
    public const string BodyKeys = "Kk12345";
    /// <summary>一鍵配色會改的字元：不拿來給裝飾共用（不然換身體顏色時裝飾也跟著變）。</summary>
    internal const string FaceKeys = "EWMP";
    /// <summary>新增顏色時可以用的字元。</summary>
    internal const string Spare = "ABFGIJLQUVabefgijlmopqrtuvw0689!#$%&*+-=?@^~";

    private readonly JsonObject _src, _dst;
    private readonly string _prefix;
    private readonly Dictionary<char, char> _keys = new();
    private readonly Dictionary<string, string> _stampNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _effectNames = new(StringComparer.Ordinal);
    private readonly Dictionary<char, (string Color, JsonNode? Cycle)> _newKeys = new();
    private readonly Dictionary<string, JsonNode> _newStamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> _newEffects = new(StringComparer.Ordinal);

    public DecorationCopier(JsonObject source, JsonObject target, string prefix)
    {
        _src = source;
        _dst = target;
        _prefix = prefix;
    }

    private JsonObject Section(JsonObject pet, string name) => pet[name] as JsonObject ?? new JsonObject();

    /// <summary>把需要新增的顏色、像素圖、特效寫進寵物（請放在 <see cref="PetDraft.Batch"/> 裡）。</summary>
    public void WriteTo(PetDraft d)
    {
        foreach (var (k, (color, cycle)) in _newKeys)
        {
            d.Set($"palette.{k}", JsonValue.Create(color));
            if (cycle != null) d.Set($"paletteCycle.{k}", cycle);
        }
        foreach (var (name, stamp) in _newStamps) d.Set($"stamps.{name}", stamp);
        foreach (var (name, fx) in _newEffects) d.Set($"effects.{name}", fx);
    }

    public char Key(char k)
    {
        if (Graphics.Stamp.IsTransparent(k) || BodyKeys.Contains(k)) return k;
        if (_keys.TryGetValue(k, out var mapped)) return mapped;
        var color = DecoJson.Str(Section(_src, "palette")[k.ToString()]);
        if (color == null) return _keys[k] = k; // 來源本身就有問題，照抄（解析時會報錯）
        var cycle = Section(_src, "paletteCycle")[k.ToString()];
        var dstPalette = Section(_dst, "palette");
        char result;
        if (dstPalette[k.ToString()] is { } existing)
            result = SameColor(DecoJson.Str(existing), color) && SameCycle(Section(_dst, "paletteCycle")[k.ToString()], cycle)
                ? k
                : FindSame(color, cycle) ?? Allocate(null, color, cycle);
        else
            result = _newKeys.ContainsKey(k) ? FindSame(color, cycle) ?? Allocate(null, color, cycle) : Allocate(k, color, cycle);
        return _keys[k] = result;
    }

    private char? FindSame(string color, JsonNode? cycle)
    {
        foreach (var (key, value) in Section(_dst, "palette"))
        {
            if (key.Length != 1 || BodyKeys.Contains(key[0]) || FaceKeys.Contains(key[0])) continue;
            if (SameColor(DecoJson.Str(value), color) && SameCycle(Section(_dst, "paletteCycle")[key], cycle)) return key[0];
        }
        foreach (var (key, (c, cy)) in _newKeys)
            if (SameColor(c, color) && SameCycle(cy, cycle)) return key;
        return null;
    }

    private char Allocate(char? preferred, string color, JsonNode? cycle)
    {
        var palette = Section(_dst, "palette");
        bool Free(char c) => !palette.ContainsKey(c.ToString()) && !_newKeys.ContainsKey(c);
        char key = preferred is { } p && Free(p) ? p : Spare.FirstOrDefault(Free);
        if (key == '\0') throw new InvalidOperationException("調色盤可用的字元用完了，請先拿掉一些裝飾");
        _newKeys[key] = (color, cycle?.DeepClone());
        return key;
    }

    private static bool SameColor(string? a, string? b)
        => a == b || Argb.TryParse(a, out var ca) && Argb.TryParse(b, out var cb) && ca == cb;

    private static bool SameCycle(JsonNode? a, JsonNode? b) => a is null ? b is null : b is not null && JsonNode.DeepEquals(a, b);

    /// <summary>複製一張像素圖，回傳在目標寵物裡的名稱（目標已經有一模一樣的就直接用）。</summary>
    public string Stamp(string name)
    {
        if (_stampNames.TryGetValue(name, out var done)) return done;
        var node = Section(_src, "stamps")[name];
        if (node == null) return _stampNames[name] = name;
        var mapped = Remap(node);
        var canon = DecoJson.StampCanon(mapped);
        var dstStamps = Section(_dst, "stamps");
        string? found = dstStamps[name] is { } same && DecoJson.StampCanon(same) == canon ? name : null;
        found ??= dstStamps.FirstOrDefault(kv => kv.Value != null && DecoJson.StampCanon(kv.Value) == canon).Key;
        found ??= _newStamps.FirstOrDefault(kv => DecoJson.StampCanon(kv.Value) == canon).Key;
        if (found == null)
        {
            found = DecoJson.Unique($"{_prefix}_{name}", n => dstStamps.ContainsKey(n) || _newStamps.ContainsKey(n));
            _newStamps[found] = mapped;
        }
        return _stampNames[name] = found;
    }

    private JsonNode Remap(JsonNode stamp)
    {
        JsonArray MapRows(JsonArray rows) => new(rows.Select(r => (JsonNode?)JsonValue.Create(new string((DecoJson.Str(r) ?? "").Select(Key).ToArray()))).ToArray());
        if (stamp is JsonArray a) return MapRows(a);
        var o = (JsonObject)stamp.DeepClone();
        if (o["rows"] is JsonArray rows) o["rows"] = MapRows(rows);
        return o;
    }

    /// <summary>複製一個特效（連同用到的像素圖），回傳在目標寵物裡的名稱。</summary>
    public string Effect(string name)
    {
        if (_effectNames.TryGetValue(name, out var done)) return done;
        if (Section(_src, "effects")[name] is not JsonObject src) return _effectNames[name] = name;
        var fx = (JsonObject)src.DeepClone();
        if (fx["frames"] is JsonArray frames)
            fx["frames"] = new JsonArray(frames.Select(f => (JsonNode?)JsonValue.Create(Stamp(DecoJson.Str(f) ?? ""))).ToArray());
        var dstEffects = Section(_dst, "effects");
        string? found = dstEffects[name] is JsonObject same && DecoJson.SameEffect(same, fx) ? name : null;
        found ??= dstEffects.FirstOrDefault(kv => kv.Value is JsonObject o && DecoJson.SameEffect(o, fx)).Key;
        if (found == null)
        {
            found = dstEffects.ContainsKey(name) || _newEffects.ContainsKey(name)
                ? DecoJson.Unique($"{_prefix}_{name}", n => dstEffects.ContainsKey(n) || _newEffects.ContainsKey(n))
                : name;
            _newEffects[found] = fx;
        }
        return _effectNames[name] = found;
    }
}

/// <summary>裝飾用到的 JSON 小工具。</summary>
internal static class DecoJson
{
    public static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static double Num(JsonNode? n, double fallback) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;

    public static JsonArray Array(JsonObject o, string key) => o[key] as JsonArray ?? new JsonArray();

    public static (double X, double Y) Pair(JsonNode? n)
        => n is JsonArray a && a.Count == 2 ? (Num(a[0], 0), Num(a[1], 0)) : (0, 0);

    public static Range2 Every(JsonObject ambient)
    {
        var n = ambient["every"];
        if (n is JsonArray a && a.Count == 2) return new Range2(Num(a[0], 1), Num(a[1], 2));
        if (n is JsonValue) return Range2.Of(Num(n, 1));
        return new Range2(1, 2);
    }

    public static IEnumerable<JsonObject> Patterns(JsonObject pet)
        => Array(pet, "patterns").OfType<JsonObject>().Where(p => Str(p["stamp"]) != null);

    /// <summary>這個欄位是這隻寵物自己加的（不是繼承來的）。</summary>
    public static bool OwnOnly(PetDraft d, string section, string key)
        => (d.Own[section] as JsonObject)?.ContainsKey(key) == true && d.GetInherited($"{section}.{key}") == null;

    /// <summary>stamps、palette、paletteCycle 以外，有幾個地方用到這個字串（像素圖被幾個地方用到）。</summary>
    public static int ReferenceCount(JsonObject pet, string value)
    {
        int n = 0;
        foreach (var (k, v) in pet)
            if (k is not ("stamps" or "palette" or "paletteCycle"))
                n += Strings(v).Count(s => s == value);
        return n;
    }

    public static string Unique(string wanted, Func<string, bool> taken)
    {
        if (!taken(wanted)) return wanted;
        for (int i = 2; ; i++)
        {
            var n = wanted + "_" + i.ToString(CultureInfo.InvariantCulture);
            if (!taken(n)) return n;
        }
    }

    private static string F(double v) => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture);

    // ───────── 特徵（用像素圖的形狀辨認，不受顏色、名稱影響） ─────────

    public static List<string>? Rows(JsonNode? stamp)
    {
        var arr = stamp as JsonArray ?? (stamp as JsonObject)?["rows"] as JsonArray;
        return arr?.Select(r => Str(r) ?? "").ToList();
    }

    public static string Mask(JsonObject pet, string? stampName)
    {
        if (stampName == null || Rows((pet["stamps"] as JsonObject)?[stampName]) is not { } rows) return "?" + stampName;
        var list = rows.Select(r => new string(r.Select(c => Graphics.Stamp.IsTransparent(c) ? '.' : '#').ToArray()).TrimEnd('.')).ToList();
        while (list.Count > 0 && list[^1].Length == 0) list.RemoveAt(list.Count - 1);
        return string.Join("/", list);
    }

    public static string PatternSig(JsonObject pet, JsonObject p)
        => $"{Mask(pet, Str(p["stamp"]))}@{F(Num(p["x"], 0))},{F(Num(p["y"], 0.5))}";

    public static string InnerSig(JsonObject pet, JsonObject inner)
        => $"inner:{Str(inner["motion"]) ?? "rise"}:{string.Join(";", Array(inner, "stamps").Select(s => Mask(pet, Str(s))))}";

    public static string AccessorySig(JsonObject pet, JsonObject acc)
    {
        var center = Str((acc["stamps"] as JsonObject)?["center"]) ?? Str(acc["stamp"]);
        return $"acc:{Str(acc["anchor"]) ?? "top"}:{Mask(pet, center)}";
    }

    public static IEnumerable<string> AccessoryStamps(JsonObject acc)
    {
        if (acc["stamps"] is JsonObject variants)
            foreach (var (_, v) in variants)
                if (Str(v) is { } s) yield return s;
        if (Str(acc["stamp"]) is { } single) yield return single;
    }

    public static string AmbientSig(JsonObject pet, JsonObject entry)
    {
        var fx = Str(entry["fx"]) ?? "";
        if ((pet["effects"] as JsonObject)?[fx] is not JsonObject e) return "fx:?" + fx;
        var (vx, vy) = Pair(e["vel"]);
        var frames = string.Join(";", Array(e, "frames").Select(f => Mask(pet, Str(f))));
        return $"fx:{Str(e["anchor"]) ?? "top"}:{F(vx)},{F(vy)}:{frames}";
    }

    public static string StampCanon(JsonNode stamp)
    {
        var rows = Rows(stamp) ?? new List<string>();
        var pivot = (stamp as JsonObject)?["pivot"]?.ToJsonString() ?? "";
        return string.Join("/", rows) + "@" + pivot;
    }

    public static bool SameEffect(JsonObject a, JsonObject b)
    {
        var x = (JsonObject)a.DeepClone();
        var y = (JsonObject)b.DeepClone();
        x.Remove("label");
        y.Remove("label");
        return JsonNode.DeepEquals(x, y);
    }

    // ───────── 寫入 ─────────

    /// <summary>設定陣列；變成空的、而且父定義也沒有時直接從檔案移除。</summary>
    public static void SetList(PetDraft d, string path, JsonArray arr)
    {
        if (arr.Count == 0 && d.GetInherited(path) is not JsonArray { Count: > 0 }) d.Reset(path);
        else d.Set(path, arr);
    }

    /// <summary>關掉動畫裡控制某個配件的通道：繼承來的寫 null，自己寫的直接移除。</summary>
    public static void DisableAccTracks(PetDraft d, JsonObject eff, string id)
    {
        string track = "acc." + id;
        if (eff["animations"] is not JsonObject anims) return;
        var clips = anims.Where(kv => (kv.Value?["tracks"] as JsonObject)?.ContainsKey(track) == true).Select(kv => kv.Key).ToList();
        if (clips.Count == 0) return;
        d.Edit(own =>
        {
            foreach (var clip in clips)
            {
                bool inherited = d.GetInherited($"animations.{clip}.tracks") is JsonObject pt && pt.ContainsKey(track);
                var ownTracks = (own["animations"] as JsonObject)?[clip]?["tracks"] as JsonObject;
                if (inherited)
                {
                    if (own["animations"] is not JsonObject oa) own["animations"] = oa = new JsonObject();
                    if (oa[clip] is not JsonObject oc) oa[clip] = oc = new JsonObject();
                    if (oc["tracks"] is not JsonObject ot) oc["tracks"] = ot = new JsonObject();
                    ot[track] = null;
                }
                else ownTracks?.Remove(track);
            }
        });
    }

    public static bool HasNullAccTracks(JsonObject own, string id)
        => own["animations"] is JsonObject anims && anims.Any(kv =>
            kv.Value?["tracks"] is JsonObject t && t.TryGetPropertyValue("acc." + id, out var v) && v is null);

    public static void RemoveNullAccTracks(JsonObject own, string id)
    {
        if (own["animations"] is not JsonObject anims) return;
        foreach (var (clip, node) in anims.ToList())
        {
            if (node is not JsonObject c || c["tracks"] is not JsonObject t) continue;
            if (t.TryGetPropertyValue("acc." + id, out var v) && v is null) t.Remove("acc." + id);
            if (t.Count == 0) c.Remove("tracks");
            if (c.Count == 0) anims.Remove(clip);
        }
        if (anims.Count == 0) own.Remove("animations");
    }

    // ───────── 拿掉裝飾後的清理 ─────────

    /// <summary>
    /// 拿掉裝飾後，把「只有它用到、而且是這隻寵物自己加的」特效、像素圖、顏色一起移除，
    /// 檔案才不會越改越亂（加上再拿掉 = 回到原本的樣子）。繼承來的、還有別的地方用到的都不動。
    /// </summary>
    public static void CollectGarbage(PetDraft d, IEnumerable<string> effects, IEnumerable<string> stamps)
    {
        var eff = d.Effective;
        var own = d.Own;
        bool OwnOnly(string section, string key) => DecoJson.OwnOnly(d, section, key);

        var removeFx = new HashSet<string>(StringComparer.Ordinal);
        var stampSet = new HashSet<string>(stamps, StringComparer.Ordinal);
        foreach (var fx in effects.Distinct())
        {
            if (!OwnOnly("effects", fx) || Mentions(eff, fx, skip: "effects")) continue;
            removeFx.Add(fx);
            if ((eff["effects"] as JsonObject)?[fx] is JsonObject e)
                foreach (var f in Array(e, "frames")) if (Str(f) is { } s) stampSet.Add(s);
        }

        var refs = StringsOutsideStamps(eff, removeFx);
        var removeStamps = stampSet.Where(s => OwnOnly("stamps", s) && !refs.Contains(s)).ToList();

        var stampsJson = eff["stamps"] as JsonObject ?? new JsonObject();
        var used = new HashSet<char>();
        foreach (var (name, st) in stampsJson)
            if (!removeStamps.Contains(name) && Rows(st) is { } rows)
                foreach (var r in rows) used.UnionWith(r);
        foreach (var s in refs) if (s.Length == 1) used.Add(s[0]);
        if (Str(eff["body"]?["ramp"]) is { } ramp) used.UnionWith(ramp);
        var candidates = new HashSet<char>();
        foreach (var s in removeStamps)
            if (Rows(stampsJson[s]) is { } rows)
                foreach (var r in rows) candidates.UnionWith(r.Where(c => !Graphics.Stamp.IsTransparent(c)));
        var removeKeys = candidates.Where(k => !used.Contains(k) && !DecorationCopier.BodyKeys.Contains(k) && OwnOnly("palette", k.ToString())).ToList();

        if (removeFx.Count + removeStamps.Count + removeKeys.Count == 0) return;
        d.Batch(() =>
        {
            foreach (var fx in removeFx) d.Reset($"effects.{fx}");
            foreach (var s in removeStamps) d.Reset($"stamps.{s}");
            foreach (var k in removeKeys)
            {
                d.Reset($"palette.{k}");
                if ((own["paletteCycle"] as JsonObject)?.ContainsKey(k.ToString()) == true && d.GetInherited($"paletteCycle.{k}") == null)
                    d.Reset($"paletteCycle.{k}");
            }
        });
    }

    /// <summary>JSON 裡（略過某個最上層欄位）有沒有等於 <paramref name="value"/> 的字串。</summary>
    private static bool Mentions(JsonObject root, string value, string skip)
    {
        foreach (var (k, v) in root)
            if (k != skip && Strings(v).Contains(value)) return true;
        return false;
    }

    /// <summary>stamps 以外（也略過要刪掉的特效）出現過的所有字串：用來判斷像素圖、顏色還有沒有被用到。</summary>
    private static HashSet<string> StringsOutsideStamps(JsonObject root, HashSet<string> skipEffects)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (k, v) in root)
        {
            if (k is "stamps" or "palette" or "paletteCycle") continue;
            if (k == "effects" && v is JsonObject fx)
            {
                foreach (var (name, e) in fx)
                    if (!skipEffects.Contains(name)) set.UnionWith(Strings(e));
                continue;
            }
            set.UnionWith(Strings(v));
        }
        return set;
    }

    private static IEnumerable<string> Strings(JsonNode? n)
    {
        switch (n)
        {
            case JsonValue v when v.TryGetValue<string>(out var s):
                yield return s;
                break;
            case JsonArray a:
                foreach (var x in a)
                    foreach (var s in Strings(x)) yield return s;
                break;
            case JsonObject o:
                foreach (var (_, x) in o)
                    foreach (var s in Strings(x)) yield return s;
                break;
        }
    }
}

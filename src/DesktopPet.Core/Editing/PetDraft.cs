using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Editing;

/// <summary>
/// 編輯中的寵物：直接編輯它自己的 pet.json（只存和父定義不同的地方），
/// 每次修改後重新套用繼承、產生完整定義，給預覽與檢查使用。
/// 寵物工作室、以及任何想用程式修改寵物的工具都用這個類別。
/// </summary>
public sealed class PetDraft
{
    private readonly Func<string, JsonObject?> _resolveParent;
    private JsonObject? _parent;

    public string Id { get; }
    /// <summary>pet.json 所在的資料夾。</summary>
    public string Directory { get; }
    public string FilePath => Path.Combine(Directory, "pet.json");

    /// <summary>這隻寵物自己的 JSON（會被修改）。</summary>
    public JsonObject Own { get; private set; }
    /// <summary>套用繼承後的完整 JSON。</summary>
    public JsonObject Effective { get; private set; } = new();
    /// <summary>最後一次沒有錯誤的完整定義（有錯誤時保留上一個好的，預覽才不會壞掉）。</summary>
    public PetDefinition? Definition { get; private set; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; private set; } = Array.Empty<Diagnostic>();
    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);
    /// <summary>有還沒存檔的修改。</summary>
    public bool Dirty { get; private set; }

    /// <summary>內容改變了（任何修改、復原、重新載入之後）。</summary>
    public event Action? Changed;

    /// <param name="resolveParent">依 id 取得「套用繼承後」的父定義 JSON（通常是 <see cref="PetLibrary.ResolvedJson"/>）。</param>
    public PetDraft(string id, string directory, JsonObject own, Func<string, JsonObject?> resolveParent)
    {
        Id = id;
        Directory = directory;
        Own = own;
        _resolveParent = resolveParent;
        Rebuild();
    }

    /// <summary>打開程式庫裡的某隻寵物。</summary>
    public static PetDraft Open(PetLibrary lib, string id)
    {
        var own = lib.OwnJson(id) ?? throw new KeyNotFoundException($"找不到寵物「{id}」");
        return new PetDraft(id, lib.SourceDirectory(id)!, own, lib.ResolvedJson);
    }

    /// <summary>以某隻寵物為基礎建立新寵物（繼承它，只複製名稱等基本資料；還沒存檔）。</summary>
    /// <param name="schema">要寫進檔案的 $schema 相對路徑（放在 repo 的 pets/ 時用 "../pet.schema.json"）。</param>
    public static PetDraft CreateFrom(PetLibrary lib, string baseId, string newId, string folder, string name, string? schema = null)
    {
        if (!PetIds.IsValid(newId)) throw new ArgumentException(PetIds.Rule, nameof(newId));
        var baseDef = lib.All.TryGetValue(baseId, out var d) ? d : throw new KeyNotFoundException($"找不到寵物「{baseId}」");
        var own = new JsonObject();
        if (schema != null) own["$schema"] = schema;
        foreach (var (k, v) in new JsonObject
        {
            ["extends"] = baseId,
            ["name"] = name,
            ["description"] = baseDef.Abstract ? "" : $"以「{baseDef.Name}」為基礎做的寵物。",
        }.ToList())
            own[k] = v?.DeepClone();
        var draft = new PetDraft(newId, Path.Combine(folder, newId), own, lib.ResolvedJson) { Dirty = true };
        return draft;
    }

    public string? Extends => Own["extends"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // ───────── 讀取 ─────────

    /// <summary>套用繼承後的值。</summary>
    public JsonNode? Get(string path) => JsonPath.Parse(path).Get(Effective);

    /// <summary>父定義的值（也就是「恢復預設」之後會變成的值）。</summary>
    public JsonNode? GetInherited(string path) => JsonPath.Parse(path).Get(_parent);

    /// <summary>這個欄位是這隻寵物自己改過的（不是繼承來的）。</summary>
    public bool IsOverridden(string path) => JsonPath.Parse(path).Container.Exists(Own);

    public double GetNumber(string path, double fallback = 0)
        => Get(path) is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;

    public string? GetString(string path)
        => Get(path) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public bool GetBool(string path, bool fallback = false)
        => Get(path) is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    public uint? GetColor(char key)
        => Argb.TryParse(GetString("palette." + key), out var c) ? c : null;

    // ───────── 修改 ─────────

    /// <summary>
    /// 設定一個欄位。和父定義一樣的值不會寫進檔案（自動恢復成繼承），檔案保持精簡。
    /// 路徑可以用 [n] 改陣列中的一個元素（例如 brain.sleep.duration[0]）。
    /// </summary>
    public void Set(string path, JsonNode? value)
    {
        var p = JsonPath.Parse(path);
        if (p.Index is { } index)
        {
            var arr = p.Container.Get(Effective) is JsonArray a ? (JsonArray)a.DeepClone() : new JsonArray();
            while (arr.Count <= index) arr.Add(0);
            arr[index] = value?.DeepClone();
            SetCore(p.Container, arr);
        }
        else SetCore(p, value?.DeepClone());
        Touch();
    }

    public void SetNumber(string path, double value, int decimals = 3)
        => Set(path, JsonValue.Create(Math.Round(value, decimals)));

    public void SetString(string path, string value) => Set(path, JsonValue.Create(value));
    public void SetBool(string path, bool value) => Set(path, JsonValue.Create(value));
    public void SetColor(char key, uint color) => Set("palette." + key, JsonValue.Create(Argb.ToHex(color)));

    /// <summary>一次設定好幾個調色盤顏色（一鍵配色）。</summary>
    public void SetColors(IReadOnlyDictionary<char, uint> colors)
    {
        foreach (var (k, c) in colors) SetCore(JsonPath.Parse("palette." + k), JsonValue.Create(Argb.ToHex(c)));
        Touch();
    }

    private void SetCore(JsonPath p, JsonNode? value)
    {
        // 程式裡建立的數字（例如 new JsonArray(3, 6) 是 int）讀的時候和檔案讀進來的不一樣：
        // 轉成文字再讀回來，和存檔、重新開啟之後完全相同
        if (value != null) value = JsonNode.Parse(value.ToJsonString());
        var inherited = p.Get(_parent);
        if (_parent != null && p.Exists(_parent) && SameValue(inherited, value) && !p.CrossesReplace(Own))
            p.Remove(Own);
        else
            p.Set(Own, value);
    }

    /// <summary>恢復成繼承的值（從這隻寵物的 pet.json 移除這個欄位）。</summary>
    public void Reset(string path)
    {
        if (JsonPath.Parse(path).Container.Remove(Own)) Touch();
    }

    /// <summary>用整份 JSON 文字取代（JSON 分頁）。格式錯誤時丟出 <see cref="JsonException"/>，內容不變。</summary>
    public void ReplaceOwn(string jsonText)
    {
        var node = JsonNode.Parse(jsonText, null, PetLibrary.JsonOptions);
        if (node is not JsonObject o) throw new JsonException("最外層必須是物件 { }");
        Own = o;
        Touch();
    }

    /// <summary>記下目前的內容（一連串修改要取消時，用 <see cref="Rollback"/> 回到這裡；例如像素編輯器按「取消」）。</summary>
    public DraftCheckpoint Checkpoint() => new((JsonObject)Own.DeepClone(), Dirty);

    /// <summary>回到 <see cref="Checkpoint"/> 時的內容（連「有沒有改過」也一起恢復）。</summary>
    public void Rollback(DraftCheckpoint checkpoint)
    {
        Own = (JsonObject)checkpoint.Own.DeepClone();
        Dirty = checkpoint.Dirty;
        Rebuild();
    }

    public string ToJson() => JsonPretty.Format(Own);

    /// <summary>存到 <see cref="FilePath"/>（先寫暫存檔再取代，避免存到一半壞掉）。</summary>
    public void Save()
    {
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, FilePath, overwrite: true);
        Dirty = false;
        Changed?.Invoke();
    }

    /// <summary>
    /// 一次做好幾個修改，最後才重新產生定義（只觸發一次 <see cref="Changed"/>）。
    /// 批次中 <see cref="Effective"/> 和 <see cref="Definition"/> 不會更新：需要的值請在開始前先讀好。
    /// </summary>
    public void Batch(Action edit)
    {
        _batch++;
        try { edit(); }
        finally
        {
            if (--_batch == 0 && _pending)
            {
                _pending = false;
                Touch();
            }
        }
    }

    /// <summary>直接修改自己的 JSON（例如名稱裡有「.」的欄位：動畫通道 acc.sprout）。</summary>
    public void Edit(Action<JsonObject> mutate)
    {
        mutate(Own);
        Touch();
    }

    private int _batch;
    private bool _pending;

    private void Touch()
    {
        Dirty = true;
        if (_batch > 0)
        {
            _pending = true;
            return;
        }
        Rebuild();
    }

    // ───────── 產生完整定義 ─────────

    /// <summary>重新套用繼承並解析。父定義在程式庫裡更新後也可以呼叫。</summary>
    public void Rebuild()
    {
        var diags = new List<Diagnostic>();
        _parent = null;
        var parentId = Extends;
        JsonObject merged;
        if (parentId != null)
        {
            _parent = parentId == Id ? null : _resolveParent(parentId);
            if (parentId == Id)
                diags.Add(new(Severity.Error, Id, "extends", "不能繼承自己"));
            else if (_parent == null)
                diags.Add(new(Severity.Error, Id, "extends", $"找不到要繼承的寵物「{parentId}」"));
            if (_parent != null)
            {
                _parent.Remove("abstract");
                merged = JsonMerge.Merge(_parent, Own);
            }
            else merged = JsonMerge.StripMarkers((JsonObject)Own.DeepClone());
        }
        else merged = JsonMerge.StripMarkers((JsonObject)Own.DeepClone());
        merged.Remove("$schema");
        Effective = merged;

        try
        {
            var def = new DefinitionParser(Id, Directory, (JsonObject)merged.DeepClone(), diags).Parse();
            if (!diags.Any(d => d.Severity == Severity.Error)) Definition = def;
        }
        catch (Exception ex)
        {
            diags.Add(new(Severity.Error, Id, "", "載入失敗：" + ex.Message));
        }
        Diagnostics = diags;
        Changed?.Invoke();
    }

    /// <summary>在假桌面上實際跑一段時間（和 petkit validate 一樣），回傳發現的問題。</summary>
    public List<Diagnostic> SmokeTest(double seconds = 30)
    {
        var list = Diagnostics.ToList();
        if (Definition == null || HasErrors) return list;
        if (Definition.Abstract) return list;
        try { TestDesktop.SmokeTest(Definition, seconds); }
        catch (Exception ex) { list.Add(new(Severity.Error, Id, "", "模擬時發生問題：" + ex.Message)); }
        return list;
    }

    private static bool SameValue(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is JsonValue va && b is JsonValue vb)
        {
            if (va.TryGetValue<double>(out var da) && vb.TryGetValue<double>(out var db)) return Math.Abs(da - db) < 1e-9;
            if (va.TryGetValue<string>(out var sa) && vb.TryGetValue<string>(out var sb))
                return sa == sb || Argb.TryParse(sa, out var ca) && Argb.TryParse(sb, out var cb) && ca == cb;
        }
        return JsonNode.DeepEquals(a, b);
    }
}

/// <summary><see cref="PetDraft.Checkpoint"/> 記下的內容。</summary>
public sealed class DraftCheckpoint
{
    internal DraftCheckpoint(JsonObject own, bool dirty)
    {
        Own = own;
        Dirty = dirty;
    }

    internal JsonObject Own { get; }
    internal bool Dirty { get; }
}

/// <summary>寵物 id 的規則與產生方式。</summary>
public static partial class PetIds
{
    public const string Rule = "id 只能用小寫英文字母、數字和底線，而且要用字母或數字開頭（例如 berry、my_slime_2）";

    [GeneratedRegex("^[a-z0-9][a-z0-9_]{0,39}$")]
    private static partial Regex Pattern();

    public static bool IsValid(string? id) => id != null && Pattern().IsMatch(id);

    /// <summary>從 <paramref name="wanted"/> 開始找一個還沒被用掉的 id（wanted、wanted_2、wanted_3…）。</summary>
    public static string Unique(string wanted, Func<string, bool> taken)
    {
        var baseId = Regex.Replace(wanted.ToLowerInvariant(), "[^a-z0-9_]", "_").Trim('_');
        if (baseId.Length == 0 || !char.IsLetterOrDigit(baseId[0])) baseId = "pet";
        baseId = Regex.Replace(baseId, "_[0-9]+$", "");
        if (baseId.Length > 34) baseId = baseId[..34];
        if (!taken(baseId)) return baseId;
        for (int i = 2; ; i++)
        {
            var id = baseId + "_" + i.ToString(CultureInfo.InvariantCulture);
            if (!taken(id)) return id;
        }
    }
}

using System.Globalization;
using System.Text.Json.Nodes;

namespace DesktopPet.Core.Editing;

/// <summary>
/// 簡單的 JSON 路徑：「body.jiggle.freq」、「palette.K」、「brain.sleep.duration[0]」。
/// 只支援物件欄位，以及最後一段的陣列索引。
/// </summary>
public readonly record struct JsonPath(string[] Keys, int? Index)
{
    public static JsonPath Parse(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路徑不能是空的", nameof(path));
        var keys = path.Split('.');
        int? index = null;
        var last = keys[^1];
        int b = last.IndexOf('[');
        if (b > 0 && last.EndsWith(']'))
        {
            index = int.Parse(last[(b + 1)..^1], CultureInfo.InvariantCulture);
            keys[^1] = last[..b];
        }
        return new JsonPath(keys, index);
    }

    /// <summary>去掉索引的路徑（陣列本身）。</summary>
    public JsonPath Container => this with { Index = null };

    public JsonNode? Get(JsonObject? root)
    {
        JsonNode? cur = root;
        foreach (var k in Keys)
        {
            if (cur is not JsonObject o || !o.TryGetPropertyValue(k, out cur)) return null;
        }
        if (Index is { } i) return cur is JsonArray a && i >= 0 && i < a.Count ? a[i] : null;
        return cur;
    }

    /// <summary>欄位存在（就算值是 null）。</summary>
    public bool Exists(JsonObject? root)
    {
        JsonNode? cur = root;
        for (int i = 0; i < Keys.Length; i++)
        {
            if (cur is not JsonObject o || !o.TryGetPropertyValue(Keys[i], out var next)) return false;
            cur = next;
        }
        return true;
    }

    /// <summary>設定值（不支援索引；中間缺少的物件會自動建立）。</summary>
    public void Set(JsonObject root, JsonNode? value)
    {
        if (Index != null) throw new InvalidOperationException("請先取出整個陣列再設定");
        var o = root;
        for (int i = 0; i < Keys.Length - 1; i++)
        {
            if (o[Keys[i]] is not JsonObject child)
            {
                child = new JsonObject();
                o[Keys[i]] = child;
            }
            o = child;
        }
        o[Keys[^1]] = value;
    }

    /// <summary>移除欄位，並清掉因此變空的上層物件。</summary>
    public bool Remove(JsonObject root)
    {
        var chain = new List<JsonObject> { root };
        var o = root;
        for (int i = 0; i < Keys.Length - 1; i++)
        {
            if (o[Keys[i]] is not JsonObject child) return false;
            chain.Add(child);
            o = child;
        }
        if (!o.Remove(Keys[^1])) return false;
        for (int i = chain.Count - 1; i > 0; i--)
        {
            if (chain[i].Count > 0) break;
            chain[i - 1].Remove(Keys[i - 1]);
        }
        return true;
    }

    /// <summary>路徑上任何一層物件寫了 "$replace": true。</summary>
    public bool CrossesReplace(JsonObject root)
    {
        JsonNode? cur = root;
        foreach (var k in Keys)
        {
            if (cur is not JsonObject o) return false;
            if (o != root && o["$replace"] is JsonValue v && v.TryGetValue<bool>(out var r) && r) return true;
            if (!o.TryGetPropertyValue(k, out cur)) return false;
        }
        return cur is JsonObject last && last["$replace"] is JsonValue lv && lv.TryGetValue<bool>(out var lr) && lr;
    }

    public override string ToString() => string.Join('.', Keys) + (Index is { } i ? $"[{i}]" : "");
}

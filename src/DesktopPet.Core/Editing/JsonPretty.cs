using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopPet.Core.Editing;

/// <summary>
/// 把 JSON 排成和手寫 pet.json 一樣好讀的樣子：短的物件、陣列（關鍵影格、像素列）放在同一行，
/// 長的才換行。欄位順序維持原樣。
/// </summary>
public static class JsonPretty
{
    private static readonly JsonSerializerOptions Value = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>單行能放多長（超過就換行）。</summary>
    public const int InlineLimit = 110;

    public static string Format(JsonNode? node)
    {
        var sb = new StringBuilder();
        Write(sb, node, 0, topLevel: true);
        sb.Append('\n');
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, JsonNode? node, int indent, bool topLevel = false)
    {
        if (!topLevel && Inline(node) is { } inline && inline.Length + indent * 2 <= InlineLimit)
        {
            sb.Append(inline);
            return;
        }
        string pad = new(' ', (indent + 1) * 2), end = new(' ', indent * 2);
        switch (node)
        {
            case JsonObject o when o.Count > 0:
                sb.Append("{\n");
                int i = 0;
                foreach (var (key, value) in o)
                {
                    sb.Append(pad).Append(Str(key)).Append(": ");
                    Write(sb, value, indent + 1);
                    if (++i < o.Count) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(end).Append('}');
                break;
            case JsonArray a when a.Count > 0:
                sb.Append("[\n");
                for (int k = 0; k < a.Count; k++)
                {
                    sb.Append(pad);
                    Write(sb, a[k], indent + 1);
                    if (k < a.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(end).Append(']');
                break;
            default:
                sb.Append(Inline(node) ?? "null");
                break;
        }
    }

    /// <summary>單行表示；物件裡還有多層物件時回傳 null（一定要換行比較好讀）。</summary>
    private static string? Inline(JsonNode? node)
    {
        switch (node)
        {
            case null: return "null";
            case JsonValue v: return v.ToJsonString(Value);
            case JsonArray a:
            {
                if (a.Count == 0) return "[]";
                var parts = new List<string>(a.Count);
                foreach (var x in a)
                {
                    if (x is JsonObject xo && xo.Count > 0 && xo.Any(p => p.Value is JsonObject or JsonArray)) return null;
                    if (Inline(x) is not { } s) return null;
                    parts.Add(s);
                }
                return "[" + string.Join(", ", parts) + "]";
            }
            case JsonObject o:
            {
                if (o.Count == 0) return "{}";
                var parts = new List<string>(o.Count);
                foreach (var (k, x) in o)
                {
                    if (x is JsonObject xo && xo.Count > 0) return null;
                    if (Inline(x) is not { } s) return null;
                    parts.Add(Str(k) + ": " + s);
                }
                return "{ " + string.Join(", ", parts) + " }";
            }
        }
        return null;
    }

    private static string Str(string s) => JsonSerializer.Serialize(s, Value);
}

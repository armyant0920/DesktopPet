using System.Text.Json.Nodes;

namespace DesktopPet.Core.Editing;

/// <summary>一種眼睛樣式：平常（睜開）、眨眼的半閉與閉上各用哪張像素圖。</summary>
public sealed record EyeStyle(string Id, string Label, string Open, string Half, string Closed);

/// <summary>一種嘴巴樣式：平常的嘴巴（表情「smile」）用哪張像素圖。</summary>
public sealed record MouthStyle(string Id, string Label, string Stamp);

/// <summary>
/// 換臉：眼睛和平常的嘴巴。只改「平常的樣子」（face.eyes.open/half/closed 與 face.mouths.smile），
/// 開心、驚訝、睡覺等表情維持原樣，所以所有動畫都不用改。像素圖在範本 _slime 裡。
/// </summary>
public static class FaceStyles
{
    public static readonly EyeStyle[] Eyes =
    {
        new("round", "圓圓眼", "eye_open", "eye_half", "eye_closed"),
        new("bean", "豆豆眼", "eye_bean", "eye_bean_half", "eye_bean_half"),
        new("big", "閃亮大眼", "eye_big", "eye_big_half", "eye_big_closed"),
        new("tall", "細長眼", "eye_tall", "eye_tall_half", "eye_tall_closed"),
        new("line", "瞇瞇眼", "eye_line", "eye_line", "eye_line"),
    };

    public static readonly MouthStyle[] Mouths =
    {
        new("smile", "微笑", "mouth_smile"),
        new("small", "小嘴", "mouth_small"),
        new("cat", "貓嘴", "mouth_cat"),
        new("fang", "虎牙", "mouth_fang"),
        new("flat", "一字嘴", "mouth_flat"),
        new("wavy", "波浪嘴", "mouth_wavy"),
        new("tongue", "吐舌頭", "mouth_tongue"),
        new("none", "沒有嘴巴", "mouth_none"),
    };

    private static bool HasStamp(PetDraft d, string name) => (d.Effective["stamps"] as JsonObject)?.ContainsKey(name) == true;

    /// <summary>這隻寵物能用的眼睛樣式（需要的像素圖都在）。</summary>
    public static IEnumerable<EyeStyle> AvailableEyes(PetDraft d)
        => Eyes.Where(e => HasStamp(d, e.Open) && HasStamp(d, e.Half) && HasStamp(d, e.Closed));

    public static IEnumerable<MouthStyle> AvailableMouths(PetDraft d) => Mouths.Where(m => HasStamp(d, m.Stamp));

    private static string? Left(JsonNode? n)
        => n is JsonArray a && a.Count > 0 ? DecoJson.Str(a[0]) : DecoJson.Str(n);

    /// <summary>目前的眼睛樣式（自己畫的眼睛 = null）。</summary>
    public static EyeStyle? CurrentEyes(PetDraft d)
    {
        var open = Left(d.Get("face.eyes.open"));
        var half = Left(d.Get("face.eyes.half"));
        return Eyes.FirstOrDefault(e => e.Open == open && e.Half == half);
    }

    public static MouthStyle? CurrentMouth(PetDraft d)
    {
        var smile = DecoJson.Str(d.Get("face.mouths.smile"));
        return Mouths.FirstOrDefault(m => m.Stamp == smile);
    }

    public static void SetEyes(PetDraft d, string id)
    {
        var style = Eyes.FirstOrDefault(e => e.Id == id) ?? throw new ArgumentException($"沒有眼睛樣式「{id}」", nameof(id));
        d.Batch(() =>
        {
            d.SetString("face.eyes.open", style.Open);
            d.SetString("face.eyes.half", style.Half);
            d.SetString("face.eyes.closed", style.Closed);
        });
    }

    public static void SetMouth(PetDraft d, string id)
    {
        var style = Mouths.FirstOrDefault(m => m.Id == id) ?? throw new ArgumentException($"沒有嘴巴樣式「{id}」", nameof(id));
        d.SetString("face.mouths.smile", style.Stamp);
    }
}

using System.Globalization;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>腳本對寵物說的一句話（<see cref="PetMarkers"/>）。欄位是 null = 不變。</summary>
public sealed record PetMarker
{
    public JobState? State { get; init; }
    public string? Text { get; init; }
    public double? Progress { get; init; }
    public string? Title { get; init; }
}

/// <summary>
/// 寵物跑的腳本可以在輸出裡用 <c>::pet</c> 開頭的一行跟寵物說話（不用另外呼叫任何程式）：
/// <code>
/// echo ::pet progress 40 正在壓縮          進度條 40%（也可以寫 40%、0.4），頭上顯示「正在壓縮」
/// echo ::pet text 下載第 3 個檔案           頭上的一句話
/// echo ::pet title 每日備份                 標題
/// echo ::pet needs-you 請插入隨身碟         跳起來叫你（腳本繼續跑）
/// echo ::pet working 繼續備份               回到進行中
/// echo ::pet done 有 3 個新檔案             開心地叫你（腳本繼續跑；適合一直盯著的腳本）
/// echo ::pet failed 網站沒有回應            冒汗叫你
/// echo ::pet idle 監控中                    沒事：寵物照常活動，不顯示在忙
/// </code>
/// 這些行不算在輸出裡（不會出現在小卡、不影響「輸出變了才叫我」）。
/// 腳本結束時還是照結束代碼決定完成或失敗。
/// </summary>
public static class PetMarkers
{
    public const string Prefix = "::pet";

    /// <summary>不是給寵物的行 = null。</summary>
    public static PetMarker? Parse(string? line)
    {
        if (line == null) return null;
        var s = line.Trim();
        if (!s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        s = s[Prefix.Length..];
        if (s.Length == 0 || !char.IsWhiteSpace(s[0])) return null; // ::petxxx 不是
        s = s.Trim();
        int sp = IndexOfSpace(s);
        var verb = (sp < 0 ? s : s[..sp]).ToLowerInvariant();
        var rest = sp < 0 ? null : s[(sp + 1)..].Trim();
        if (rest is { Length: 0 }) rest = null;
        if (rest != null) rest = ClaudeHooks.Cap(rest, 80);

        switch (verb)
        {
            case "progress":
            {
                if (rest == null) return null;
                int sp2 = IndexOfSpace(rest);
                var num = sp2 < 0 ? rest : rest[..sp2];
                var text = sp2 < 0 ? null : rest[(sp2 + 1)..].Trim();
                if (ParseProgress(num) is not { } p) return null;
                return new PetMarker { Progress = p, Text = text is { Length: > 0 } ? text : null };
            }
            case "text" or "say":
                return rest == null ? null : new PetMarker { Text = rest };
            case "title":
                return rest == null ? null : new PetMarker { Title = ClaudeHooks.Cap(rest, 60) };
        }
        return SignalPayloads.ParseState(verb) is { } state ? new PetMarker { State = state, Text = rest } : null;
    }

    /// <summary>40、40%、0.4 → 0.4；超出 0～1 的夾住。</summary>
    public static double? ParseProgress(string s)
    {
        s = s.Trim();
        bool percent = s.EndsWith('%');
        if (percent) s = s[..^1];
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return null;
        if (percent || v > 1) v /= 100;
        return Math.Clamp(v, 0, 1);
    }

    private static int IndexOfSpace(string s)
    {
        for (int i = 0; i < s.Length; i++)
            if (char.IsWhiteSpace(s[i])) return i;
        return -1;
    }
}

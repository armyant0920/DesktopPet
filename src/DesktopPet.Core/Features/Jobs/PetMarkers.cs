using System.Globalization;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>腳本對寵物說的一句話（<see cref="PetMarkers"/>）。欄位是 null = 不變。</summary>
public sealed record PetMarker
{
    public JobState? State { get; init; }
    public string? Text { get; init; }
    public double? Progress { get; init; }
    public string? Title { get; init; }
    /// <summary>流程裡給後面的步驟用的值（<c>::pet set 名稱=值</c>）；null = 沒有。</summary>
    public KeyValuePair<string, string>? Set { get; init; }
    /// <summary>這次不用做了（<c>::pet skip 原因</c>）：流程安靜結束。null = 沒有；空字串 = 沒說原因。</summary>
    public string? Skip { get; init; }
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
/// echo ::pet set dest=D:\歸檔\A001          （流程）後面的步驟可以用 {dest}、%PET_DEST%
/// echo ::pet skip 還沒有完成.txt            （流程）條件不符：這次安靜結束，不通知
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

        // 這兩個的內容不截短（路徑可能很長）
        switch (verb)
        {
            case "set":
            {
                int eq = rest?.IndexOf('=') ?? -1;
                if (rest == null || eq <= 0) return null;
                var name = rest[..eq].Trim();
                var value = rest[(eq + 1)..].Trim();
                if (!IsName(name)) return null;
                if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
                return new PetMarker { Set = new(name.ToLowerInvariant(), ClaudeHooks.Cap(value, 2000)) };
            }
            case "skip":
                return new PetMarker { Skip = rest == null ? "" : ClaudeHooks.Cap(rest, 200) };
        }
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

    /// <summary>可以當作值的名稱：英文字母或底線開頭，後面是英文字母、數字、底線，最多 40 個字。</summary>
    public static bool IsName(string name)
    {
        if (name.Length is 0 or > 40 || !(char.IsAsciiLetter(name[0]) || name[0] == '_')) return false;
        foreach (var c in name)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
        return true;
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

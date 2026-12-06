using System.Globalization;

namespace DesktopPet.Core.Features.Flows;

/// <summary>定時觸發：每 N 分鐘，或每天（每週幾）幾點。純函式，方便測試。</summary>
public static class FlowSchedule
{
    /// <summary>剛開啟 DesktopPet 前一點點的時間也算（不然 09:00:00 開機、09:00:01 開好就錯過了）。</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(2);

    private static readonly string[] DayNames = { "日", "一", "二", "三", "四", "五", "六" };

    /// <summary>"9:00"、"09:00"、"13:30" → 時間；看不懂 = null。</summary>
    public static TimeSpan? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Replace('：', ':').Split(':');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            || h is < 0 or > 23 || m is < 0 or > 59)
            return null;
        return new TimeSpan(h, m, 0);
    }

    /// <summary>"09:00, 13:30" → ["09:00","13:30"]（看不懂的也留著，讓檢查時說出來）。</summary>
    public static List<string> SplitTimes(string text)
        => text.Split(new[] { ',', '，', '、', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => ParseTime(t) is { } ts ? $"{ts.Hours:00}:{ts.Minutes:00}" : t).Distinct().ToList();

    public static List<TimeSpan> Times(FlowTrigger t)
        => t.At.Select(ParseTime).Where(x => x != null).Select(x => x!.Value).Distinct().OrderBy(x => x).ToList();

    private static bool DayOk(FlowTrigger t, DateTime day) => t.Days.Count == 0 || t.Days.Contains((int)day.DayOfWeek);

    /// <summary>不晚於 now 的最近一次「每天幾點」（往回找 8 天）；沒有 = null。</summary>
    public static DateTime? LastSlot(FlowTrigger t, DateTime now)
    {
        var times = Times(t);
        if (times.Count == 0) return null;
        for (int d = 0; d <= 8; d++)
        {
            var day = now.Date.AddDays(-d);
            if (!DayOk(t, day)) continue;
            for (int i = times.Count - 1; i >= 0; i--)
            {
                var slot = day + times[i];
                if (slot <= now) return slot;
            }
        }
        return null;
    }

    /// <summary>now 之後的下一次「每天幾點」。</summary>
    public static DateTime? NextSlot(FlowTrigger t, DateTime now)
    {
        var times = Times(t);
        if (times.Count == 0) return null;
        for (int d = 0; d <= 8; d++)
        {
            var day = now.Date.AddDays(d);
            if (!DayOk(t, day)) continue;
            foreach (var ts in times)
            {
                var slot = day + ts;
                if (slot > now) return slot;
            }
        }
        return null;
    }

    /// <summary>從什麼時候開始算（上次執行；沒執行過 = 建立的時間；錯過的不補跑時，不早於 DesktopPet 開啟的時間）。</summary>
    private static DateTime Since(FlowTrigger t, FlowState s, DateTime appStart)
    {
        var since = s.LastRun ?? s.Created;
        if (!t.CatchUp && since < appStart - StartGrace) since = appStart - StartGrace;
        return since;
    }

    /// <summary>現在該跑了嗎？</summary>
    public static bool IsDue(FlowTrigger t, FlowState s, DateTime now, DateTime appStart)
    {
        if (t.Kind != FlowTriggerKind.Schedule) return false;
        if (t.EveryMinutes > 0)
        {
            var since = s.LastRun ?? s.Created;
            // 錯過的不補跑：從開啟 DesktopPet 的時候重新算
            if (!t.CatchUp && since < appStart) since = appStart;
            return now >= since.AddMinutes(t.EveryMinutes);
        }
        if (LastSlot(t, now) is not { } slot) return false;
        return slot > (s.LastRun ?? s.Created) && slot >= Since(t, s, appStart);
    }

    /// <summary>下一次什麼時候（選單顯示用）。</summary>
    public static DateTime? Next(FlowTrigger t, FlowState s, DateTime now, DateTime appStart)
    {
        if (t.Kind != FlowTriggerKind.Schedule) return null;
        if (t.EveryMinutes > 0)
        {
            var since = s.LastRun ?? s.Created;
            if (!t.CatchUp && since < appStart) since = appStart;
            var next = since.AddMinutes(t.EveryMinutes);
            return next < now ? now : next;
        }
        return NextSlot(t, now);
    }

    /// <summary>一句話說明觸發條件。</summary>
    public static string Describe(FlowTrigger t, Func<string, string?>? flowName = null)
    {
        switch (t.Kind)
        {
            case FlowTriggerKind.Schedule:
                if (t.EveryMinutes > 0)
                    return t.EveryMinutes % 60 == 0 && t.EveryMinutes >= 60 ? $"每 {t.EveryMinutes / 60} 小時" : $"每 {t.EveryMinutes} 分鐘";
                var times = string.Join("、", Times(t).Select(x => $"{x.Hours:00}:{x.Minutes:00}"));
                return $"{DaysText(t.Days)} {times}";
            case FlowTriggerKind.Folder:
                var name = string.IsNullOrWhiteSpace(t.Folder) ? "（沒有設定）" : Path.GetFileName(t.Folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : t.Folder;
                return $"「{name}」有變化" + (string.IsNullOrWhiteSpace(t.Pattern) ? "" : $"（{t.Pattern}）");
            case FlowTriggerKind.AfterFlow:
                var other = t.AfterFlow != null ? flowName?.Invoke(t.AfterFlow) ?? "（不見了）" : "（沒有設定）";
                return $"「{other}」" + (t.When switch { "failed" => "失敗之後", "any" => "結束之後", _ => "成功之後" });
            case FlowTriggerKind.Startup:
                return "DesktopPet 開啟時";
            case FlowTriggerKind.Files:
                return "拖檔案給寵物" + (string.IsNullOrWhiteSpace(t.Pattern) ? "" : $"（{t.Pattern}）") + (t.EachFile ? "，每個檔案各跑一次" : "");
            default:
                return "手動";
        }
    }

    public static string DaysText(IReadOnlyCollection<int> days)
    {
        var set = days.Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d).ToList();
        if (set.Count is 0 or 7) return "每天";
        if (set.SequenceEqual(new[] { 1, 2, 3, 4, 5 })) return "週一到週五";
        if (set.SequenceEqual(new[] { 0, 6 })) return "週末";
        return "每週" + string.Join("、", set.Select(d => DayNames[d]));
    }
}

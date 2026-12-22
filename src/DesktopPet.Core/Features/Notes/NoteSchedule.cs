using System.Globalization;

namespace DesktopPet.Core.Features.Notes;

/// <summary>
/// 便利貼什麼時候叫你（純函式，測試在 NoteTests）：
/// <list type="bullet">
/// <item>不重複的：<see cref="Note.Due"/> 到了叫一次（<see cref="Note.Fired"/>），你按完成才算完成。</item>
/// <item>重複的：到了就叫，同時把 <see cref="Note.Due"/> 換成下一次；電腦關著錯過好幾次的，開機後只補叫一次。</item>
/// <item>「等一下再提醒」：<see cref="Note.Snooze"/> 到了再叫一次，不影響原本的時間。</item>
/// </list>
/// </summary>
public static class NoteSchedule
{
    /// <summary>現在要叫嗎？</summary>
    public static bool ShouldFire(Note n, DateTime now)
    {
        if (n.Done) return false;
        if (n.Snooze is { } s && s <= now) return true;
        return n.Due is { } d && d <= now && !n.Fired;
    }

    /// <summary>叫過了：記下來（重複的換成下一次的時間）。</summary>
    public static void MarkFired(Note n, DateTime now)
    {
        if (n.Snooze is { } s && s <= now) n.Snooze = null;
        if (n.Due is not { } d || d > now) return;
        if (n.Repeat != NoteRepeat.None)
        {
            n.Due = Next(n.Repeat, d, now);
            n.Fired = false;
        }
        else n.Fired = true;
    }

    /// <summary>等一下再提醒。</summary>
    public static void SnoozeUntil(Note n, DateTime until) => n.Snooze = until;

    /// <summary>
    /// 完成：不重複的 = 打勾；重複的 = 這一次好了（時間已經換成下一次，只清掉「等一下再提醒」）。
    /// </summary>
    public static void Complete(Note n, DateTime now)
    {
        n.Snooze = null;
        if (n.Repeat != NoteRepeat.None) return;
        n.Done = true;
        n.DoneAt = now;
        n.Updated = now;
    }

    /// <summary>取消打勾。時間已經過了的不會再叫（要再叫請重新設定時間）。</summary>
    public static void Reopen(Note n, DateTime now)
    {
        n.Done = false;
        n.DoneAt = null;
        n.Updated = now;
    }

    /// <summary>
    /// 設定提醒時間（null = 拿掉提醒）。重複的：時間已經過了就從下一次開始；不重複的：過去的時間馬上叫。
    /// </summary>
    public static void SetDue(Note n, DateTime? due, NoteRepeat repeat, DateTime now)
    {
        n.Snooze = null;
        n.Fired = false;
        n.Updated = now;
        if (due is not { } d)
        {
            n.Due = null;
            n.Repeat = NoteRepeat.None;
            return;
        }
        d = Trim(d);
        n.Repeat = repeat;
        // 不合規則的日期（「平日」給了星期六）：從那一天之後的第一次；已經過了：從現在之後的第一次
        n.Due = repeat != NoteRepeat.None && (d <= now || !Matches(repeat, d)) ? Next(repeat, d, d > now ? d.AddMinutes(-1) : now) : d;
        if (n.Done && n.Due > now) Reopen(n, now);
    }

    /// <summary>重複的提醒在 <paramref name="now"/> 之後的第一次（時間、星期、日期照 <paramref name="anchor"/>）。</summary>
    public static DateTime Next(NoteRepeat repeat, DateTime anchor, DateTime now)
    {
        var time = anchor.TimeOfDay;
        switch (repeat)
        {
            case NoteRepeat.Daily:
            {
                var d = now.Date + time;
                return d > now ? d : d.AddDays(1);
            }
            case NoteRepeat.Weekdays:
            {
                var d = now.Date + time;
                for (int i = 0; i < 8; i++, d = d.AddDays(1))
                    if (d > now && IsWeekday(d)) return d;
                return d;
            }
            case NoteRepeat.Weekly:
            {
                var d = now.Date.AddDays(((int)anchor.DayOfWeek - (int)now.DayOfWeek + 7) % 7) + time;
                return d > now ? d : d.AddDays(7);
            }
            case NoteRepeat.Monthly:
            {
                for (int i = 0; i < 14; i++)
                {
                    var month = new DateTime(now.Year, now.Month, 1).AddMonths(i);
                    var d = month.AddDays(Math.Min(anchor.Day, DateTime.DaysInMonth(month.Year, month.Month)) - 1) + time;
                    if (d > now) return d;
                }
                return anchor;
            }
            default:
                return anchor;
        }
    }

    private static bool Matches(NoteRepeat repeat, DateTime d) => repeat != NoteRepeat.Weekdays || IsWeekday(d);

    private static bool IsWeekday(DateTime d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>只到分鐘。</summary>
    public static DateTime Trim(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, d.Kind);

    // ───────── 給人看的 ─────────

    private static readonly string[] WeekNames = { "日", "一", "二", "三", "四", "五", "六" };

    public static string WeekName(DayOfWeek d) => WeekNames[(int)d];

    /// <summary>「今天 09:00」「明天 14:30」「12/25（四）09:00」「2027/1/5（二）09:00」。</summary>
    public static string When(DateTime d, DateTime now)
    {
        var time = d.ToString("HH:mm", CultureInfo.InvariantCulture);
        var days = (d.Date - now.Date).Days;
        if (days == 0) return "今天 " + time;
        if (days == 1) return "明天 " + time;
        if (days == 2) return "後天 " + time;
        if (days == -1) return "昨天 " + time;
        var date = d.Year == now.Year ? $"{d.Month}/{d.Day}" : $"{d.Year}/{d.Month}/{d.Day}";
        return $"{date}（{WeekName(d.DayOfWeek)}）{time}";
    }

    /// <summary>重複的方式：「每天」「平日」「每週三」「每月 5 號」。</summary>
    public static string RepeatName(NoteRepeat r, DateTime anchor) => r switch
    {
        NoteRepeat.Daily => "每天",
        NoteRepeat.Weekdays => "平日",
        NoteRepeat.Weekly => "每週" + WeekName(anchor.DayOfWeek),
        NoteRepeat.Monthly => $"每月 {anchor.Day} 號",
        _ => "",
    };

    /// <summary>
    /// 便利貼上的一行：「明天 09:00」「每天 09:00・下次 明天 09:00」「時間到了：今天 09:00」；沒有提醒 = null。
    /// </summary>
    public static string? Describe(Note n, DateTime now)
    {
        if (n.Due is not { } d) return null;
        string text;
        if (n.Repeat != NoteRepeat.None)
            text = $"{RepeatName(n.Repeat, d)} {d:HH:mm}・下次 {When(d, now)}";
        else if (n.Done || !n.Fired && d > now)
            text = When(d, now);
        else
            text = "時間到了：" + When(d, now);
        if (n.Snooze is { } s && !n.Done) text += $"・{s:HH:mm} 再提醒";
        return text;
    }

    /// <summary>時間到了、還沒完成（清單上標紅色）。</summary>
    public static bool Overdue(Note n, DateTime now) => !n.Done && n.Repeat == NoteRepeat.None && n.Due is { } d && d <= now;

    /// <summary>
    /// 清單的順序：沒完成的在前面（有時間的照時間，沒有時間的照最後修改，新的在前）；完成的在最後（最近完成的在前）。
    /// </summary>
    public static IEnumerable<Note> Order(IEnumerable<Note> notes)
        => notes.OrderBy(n => n.Done ? 1 : 0)
            .ThenBy(n => n.Done ? 0 : n.Due == null ? 1 : 0)
            .ThenBy(n => n.Done ? DateTime.MinValue : n.Snooze is { } s && (n.Due == null || s < n.Due) ? s : n.Due ?? DateTime.MinValue)
            .ThenByDescending(n => n.Done ? n.DoneAt ?? n.Updated : n.Updated);
}

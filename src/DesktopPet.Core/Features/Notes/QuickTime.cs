using System.Text.RegularExpressions;

namespace DesktopPet.Core.Features.Notes;

/// <summary>從便利貼的文字抓到的提醒時間。<see cref="Text"/> = 拿掉時間之後的文字。</summary>
public sealed record QuickTimeResult(string Text, DateTime Due, NoteRepeat Repeat, string Matched);

/// <summary>
/// 從一句話裡抓出提醒時間（純函式，測試在 NoteTests）：
/// 「30 分鐘後 開會」「明天下午 3 點半 交報表」「週五 10:00」「12/25 晚上 8 點」「每天 9 點 吃藥」「平日 8:30」「每週一 10 點」「每月 5 號」。
/// <list type="bullet">
/// <item>只有日期沒有時間 = 09:00；只說「早上／中午／下午／晚上」= 9／12／14／20 點。</item>
/// <item>只有時間沒有日期 = 今天，已經過了就是明天。</item>
/// <item>沒說上午下午的 1～5 點當作下午（很少人把提醒設在凌晨）。</item>
/// <item>日期已經過了（沒寫年份）= 明年；星期幾 = 接下來的那一天（「下週五」= 下一週的星期五）。</item>
/// </list>
/// 抓錯的時候，記下來之前的預覽看得到，可以改掉或拿掉時間。
/// </summary>
public static class QuickTime
{
    private const RegexOptions Opt = RegexOptions.CultureInvariant;

    private const string Cn = "[零〇一二兩三四五六七八九十]{1,3}";

    private static readonly Regex Relative = new(
        @"(?<n>\d{1,3}|[一二兩三四五六七八九十]{1,3}|半)\s*(?:個)?\s*(?<half>半)?\s*(?<u>分鐘|分|小時|鐘頭|天)\s*(?:之)?後", Opt);

    private static readonly Regex Absolute = new(
        @"(?<rep>每天|每日|天天|平日|工作日|每個?工作天|(?:週|周|星期|禮拜)一到(?:週|周|星期|禮拜)?五|每個?(?:週|周|星期|禮拜)(?<rwd>[一二三四五六日天])|每個?月\s*(?<rmd>\d{1,2}|" + Cn + @")\s*(?:號|日))?"
        + @"\s*"
        + @"(?<day>今天|今日|今晚|明天|明日|明早|明晚|大後天|後天|(?<nx>下下個?|下個?|這個?|本)?(?:週|周|星期|禮拜)(?<wd>[一二三四五六日天])|(?:(?<y>\d{4})\s*[/\-年]\s*)?(?<mo>\d{1,2})\s*(?:/|月)\s*(?<d>\d{1,2})\s*(?:日|號)?)?"
        + @"\s*"
        + @"(?<per>早上|上午|清晨|中午|下午|傍晚|晚上|凌晨|半夜)?"
        + @"\s*"
        // 「第 3 點」「3 點 2 個人」不算：分鐘要緊接在「點」後面，或寫出「分」
        + @"(?<time>(?<![第\d])(?<h>\d{1,2}|" + Cn + @")\s*(?:[:：]\s*(?<m>\d{2})|(?:點鐘|點|時)(?:\s*(?<half>半)|(?<m2>\d{1,2}|" + Cn + @")(?:\s*分)?|\s+(?<m2>\d{1,2}|" + Cn + @")\s*分)?))?", Opt);

    /// <summary>預覽用的一句話：「明天 09:00」「每天 09:00・第一次 明天 09:00」。</summary>
    public static string Describe(QuickTimeResult q, DateTime now)
        => q.Repeat == NoteRepeat.None
            ? NoteSchedule.When(q.Due, now)
            : $"{NoteSchedule.RepeatName(q.Repeat, q.Due)} {q.Due:HH:mm}・第一次 {NoteSchedule.When(q.Due, now)}";

    /// <summary>抓不到時間 = null。</summary>
    public static QuickTimeResult? Parse(string? text, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        now = NoteSchedule.Trim(now);
        if (Relative.Match(text) is { Success: true } r && RelativeDue(r, now) is { } rd)
            return Result(text, r, rd, NoteRepeat.None);
        foreach (Match m in Absolute.Matches(text))
        {
            if (m.Length == 0) continue;
            if (!m.Groups["rep"].Success && !m.Groups["day"].Success && !m.Groups["time"].Success) continue;
            if (AbsoluteDue(m, now) is { } a) return Result(text, m, a.Due, a.Repeat);
        }
        return null;
    }

    private static QuickTimeResult Result(string text, Match m, DateTime due, NoteRepeat repeat)
    {
        var rest = (text[..m.Index] + " " + text[(m.Index + m.Length)..]).Trim();
        rest = Regex.Replace(rest, @"[ \t]{2,}", " ");
        rest = rest.Trim(' ', '\t', '，', ',', '。', '：', ':', '、');
        if (rest.Length == 0) rest = text.Trim();
        return new QuickTimeResult(rest, due, repeat, m.Value.Trim());
    }

    private static DateTime? RelativeDue(Match m, DateTime now)
    {
        double n = m.Groups["n"].Value == "半" ? 0.5 : Number(m.Groups["n"].Value) ?? -1;
        if (n < 0) return null;
        if (m.Groups["half"].Success) n += 0.5;
        if (n <= 0) return null;
        return m.Groups["u"].Value switch
        {
            "分鐘" or "分" => n <= 24 * 60 ? now.AddMinutes(n) : null,
            "小時" or "鐘頭" => n <= 24 * 14 ? now.AddMinutes(Math.Round(n * 60)) : null,
            _ => n <= 3650 ? now.AddDays(Math.Round(n)) : null,
        };
    }

    private static (DateTime Due, NoteRepeat Repeat)? AbsoluteDue(Match m, DateTime now)
    {
        var day = m.Groups["day"].Value;
        var per = m.Groups["per"].Value;
        if (per.Length == 0) per = day switch { "今晚" or "明晚" => "晚上", "明早" => "早上", _ => "" };

        // 時間
        int hour, minute = 0;
        bool hasTime = m.Groups["time"].Success;
        if (hasTime)
        {
            if (Number(m.Groups["h"].Value) is not { } h || h > 24) return null;
            hour = h;
            if (m.Groups["m"].Success) minute = int.Parse(m.Groups["m"].Value);
            else if (m.Groups["half"].Success) minute = 30;
            else if (m.Groups["m2"].Success)
            {
                if (Number(m.Groups["m2"].Value) is not { } mm) return null;
                minute = mm;
            }
            if (minute > 59) return null;
            if (hour == 24) hour = 0;
            switch (per)
            {
                case "下午" or "傍晚" or "晚上" when hour < 12: hour += 12; break;
                case "中午" when hour <= 3: hour += 12; break;
                case "凌晨" or "半夜" when hour == 12: hour = 0; break;
                case "" when hour is >= 1 and <= 5: hour += 12; break;
            }
        }
        else
        {
            hour = per switch { "中午" => 12, "下午" => 14, "傍晚" => 17, "晚上" => 20, "凌晨" or "半夜" => 0, _ => 9 };
        }
        if (hour > 23) return null;
        var time = new TimeSpan(hour, minute, 0);

        // 重複
        var repeat = NoteRepeat.None;
        DateTime? repeatAnchor = null;
        if (m.Groups["rep"].Success)
        {
            if (m.Groups["rwd"].Success)
            {
                repeat = NoteRepeat.Weekly;
                repeatAnchor = ThisWeek(now, WeekDay(m.Groups["rwd"].Value)) + time;
            }
            else if (m.Groups["rmd"].Success)
            {
                if (Number(m.Groups["rmd"].Value) is not { } md || md is < 1 or > 31) return null;
                repeat = NoteRepeat.Monthly;
                // 只用到「幾號」與時間（2000 年 1 月有 31 天）；沒有那一天的月份由 Next 用最後一天
                repeatAnchor = new DateTime(2000, 1, md) + time;
            }
            else repeat = m.Groups["rep"].Value is "每天" or "每日" or "天天" ? NoteRepeat.Daily : NoteRepeat.Weekdays;
        }

        // 日期
        DateTime date;
        if (m.Groups["day"].Success)
        {
            if (DayOf(m, now, time) is not { } dd) return null;
            date = dd;
        }
        else if (repeat != NoteRepeat.None)
            return (NoteSchedule.Next(repeat, repeatAnchor ?? now.Date + time, now), repeat);
        else if (hasTime)
        {
            var today = now.Date + time;
            return (today > now ? today : today.AddDays(1), NoteRepeat.None);
        }
        else return null;

        var due = date + time;
        // 重複又有日期（「下週一開始每天 9 點」）：從那一天開始的第一次
        if (repeat != NoteRepeat.None)
        {
            var from = due.AddMinutes(-1);
            due = NoteSchedule.Next(repeat, repeatAnchor ?? due, from > now ? from : now);
        }
        return (due, repeat);
    }

    private static DateTime? DayOf(Match m, DateTime now, TimeSpan time)
    {
        var today = now.Date;
        switch (m.Groups["day"].Value)
        {
            case "今天" or "今日" or "今晚": return today;
            case "明天" or "明日" or "明早" or "明晚": return today.AddDays(1);
            case "後天": return today.AddDays(2);
            case "大後天": return today.AddDays(3);
        }
        if (m.Groups["wd"].Success)
        {
            var target = ThisWeek(now, WeekDay(m.Groups["wd"].Value));
            var nx = m.Groups["nx"].Value;
            if (nx.StartsWith("下下", StringComparison.Ordinal)) return target.AddDays(14);
            if (nx.StartsWith("下", StringComparison.Ordinal)) return target.AddDays(7);
            // 「週五」「這週五」：接下來的那一天（已經過了 = 下一週）
            return target + time > now ? target : target.AddDays(7);
        }
        if (m.Groups["mo"].Success)
        {
            int mo = int.Parse(m.Groups["mo"].Value), d = int.Parse(m.Groups["d"].Value);
            int year = m.Groups["y"].Success ? int.Parse(m.Groups["y"].Value) : now.Year;
            if (mo is < 1 or > 12 || year is < 2000 or > 2200 || d < 1 || d > DateTime.DaysInMonth(year, mo)) return null;
            var date = new DateTime(year, mo, d);
            if (!m.Groups["y"].Success && date + time <= now)
            {
                if (d > DateTime.DaysInMonth(year + 1, mo)) return null;
                date = new DateTime(year + 1, mo, d);
            }
            return date;
        }
        return null;
    }

    /// <summary>這一週（星期一開始）的星期幾。</summary>
    private static DateTime ThisWeek(DateTime now, DayOfWeek day)
    {
        int Index(DayOfWeek d) => ((int)d + 6) % 7; // 星期一 = 0
        return now.Date.AddDays(Index(day) - Index(now.DayOfWeek));
    }

    private static DayOfWeek WeekDay(string s) => s switch
    {
        "一" => DayOfWeek.Monday,
        "二" => DayOfWeek.Tuesday,
        "三" => DayOfWeek.Wednesday,
        "四" => DayOfWeek.Thursday,
        "五" => DayOfWeek.Friday,
        "六" => DayOfWeek.Saturday,
        _ => DayOfWeek.Sunday,
    };

    /// <summary>阿拉伯數字或中文數字（零～九十九）。</summary>
    public static int? Number(string s)
    {
        if (s.Length == 0) return null;
        if (int.TryParse(s, out var n)) return n;
        static int Digit(char c) => c switch
        {
            '零' or '〇' => 0, '一' => 1, '二' or '兩' => 2, '三' => 3, '四' => 4,
            '五' => 5, '六' => 6, '七' => 7, '八' => 8, '九' => 9, _ => -1,
        };
        int ten = s.IndexOf('十');
        if (ten < 0)
        {
            if (s.Length != 1) return null;
            int d = Digit(s[0]);
            return d >= 0 ? d : null;
        }
        if (s.IndexOf('十', ten + 1) >= 0) return null;
        int tens = 1, ones = 0;
        if (ten > 0)
        {
            if (ten != 1 || (tens = Digit(s[0])) <= 0) return null;
        }
        if (ten < s.Length - 1)
        {
            if (ten != s.Length - 2 || (ones = Digit(s[^1])) < 0) return null;
        }
        return tens * 10 + ones;
    }
}

using System.Globalization;

namespace DesktopPet.Core.Features.Memory;

/// <summary>「程式與連接埠」視窗要看哪些行程。</summary>
public enum ProcessFilter
{
    /// <summary>你自己的程式（同使用者、同登入階段）。</summary>
    Mine,
    /// <summary>有在聽連接埠的。</summary>
    Ports,
    /// <summary>全部（包含系統、別的使用者的）。</summary>
    All,
}

/// <summary>
/// 搜尋框的內容。空白分開的每個字都要符合（AND）：
/// <list type="bullet">
/// <item>數字（<c>5000</c>）：PID 或連接埠剛好是這個數字</item>
/// <item><c>:5000</c>、<c>port:5000</c>：只比連接埠；<c>pid:1234</c>：只比 PID</item>
/// <item>其他：名稱（含 .exe）、檔案描述、視窗標題、路徑、命令列裡有這段字（不分大小寫）</item>
/// </list>
/// </summary>
public sealed class ProcessQuery
{
    private enum Kind { Text, Number, Port, Pid }
    private readonly List<(Kind Kind, string Text, int Number)> _terms = new();

    public bool IsEmpty => _terms.Count == 0;

    public static ProcessQuery Parse(string? text)
    {
        var q = new ProcessQuery();
        foreach (var raw in (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim();
            if (TryPrefixed(t, "port:", out int port) || TryPrefixed(t, ":", out port)) q._terms.Add((Kind.Port, t, port));
            else if (TryPrefixed(t, "pid:", out int pid)) q._terms.Add((Kind.Pid, t, pid));
            else if (TryNumber(t, out int n)) q._terms.Add((Kind.Number, t, n));
            else q._terms.Add((Kind.Text, t, 0));
        }
        return q;
    }

    private static bool TryPrefixed(string t, string prefix, out int n)
    {
        n = 0;
        return t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && TryNumber(t[prefix.Length..], out n);
    }

    private static bool TryNumber(string t, out int n)
        => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out n);

    public bool Matches(ProcessSample p)
    {
        foreach (var (kind, text, n) in _terms)
        {
            bool ok = kind switch
            {
                Kind.Port => HasPort(p, n),
                Kind.Pid => p.Pid == n,
                Kind.Number => p.Pid == n || HasPort(p, n),
                _ => Contains(p.Name + ".exe", text) || Contains(p.Description, text) || Contains(p.WindowTitle, text)
                     || Contains(p.Path, text) || Contains(p.CommandLine, text),
            };
            if (!ok) return false;
        }
        return true;
    }

    private static bool HasPort(ProcessSample p, int port) => p.Ports.Any(u => u.Port == port);

    private static bool Contains(string? haystack, string needle)
        => haystack != null && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    /// <summary>篩選＋搜尋。</summary>
    public static IEnumerable<ProcessSample> Apply(IEnumerable<ProcessSample> all, ProcessFilter filter, ProcessQuery query)
        => all.Where(p => filter switch
        {
            ProcessFilter.Mine => p.Mine,
            ProcessFilter.Ports => p.Ports.Count > 0,
            _ => true,
        } && query.Matches(p));
}

/// <summary>行程的上下關係（用 <see cref="ProcessSample.ParentPid"/>）：「連子行程一起結束」用。</summary>
public static class ProcessFamily
{
    /// <summary>
    /// 某個行程底下的所有行程（子、孫…），越深的越前面（先結束最底下的）。
    /// 比上層還早開始的不算（上層結束後 pid 被重複使用）。
    /// </summary>
    public static List<ProcessSample> Descendants(IReadOnlyCollection<ProcessSample> all, int pid)
    {
        var byPid = new Dictionary<int, ProcessSample>();
        foreach (var p in all) byPid[p.Pid] = p;
        var children = all.Where(p => p.ParentPid != p.Pid).GroupBy(p => p.ParentPid).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<ProcessSample>();
        var seen = new HashSet<int> { pid };
        void Walk(ProcessSample parent, int depth)
        {
            if (depth > 32 || !children.TryGetValue(parent.Pid, out var list)) return;
            foreach (var c in list)
            {
                if (parent.Started != 0 && c.Started != 0 && c.Started < parent.Started) continue;
                if (!seen.Add(c.Pid)) continue;
                Walk(c, depth + 1);
                result.Add(c);
            }
        }
        if (byPid.TryGetValue(pid, out var root)) Walk(root, 0);
        return result;
    }
}

/// <summary>清單上的一列：<see cref="Gone"/> = 已經結束（先變灰，清單重新排序時才拿掉）。</summary>
public sealed class ProcessRow
{
    public required ProcessSample Sample { get; set; }
    public bool Gone { get; set; }
    public (int Pid, long Started) Key => (Sample.Pid, Sample.Started);
}

/// <summary>
/// 清單的順序：沒有凍結時照排序重排；凍結時（滑鼠在清單上、選了東西、按了暫停）順序完全不動，
/// 只更新數字，結束的變灰，新的接在最後面，你要點的那一列不會跑掉。
/// </summary>
public sealed class StableOrder
{
    private readonly List<ProcessRow> _rows = new();
    public IReadOnlyList<ProcessRow> Rows => _rows;

    public void Update(IEnumerable<ProcessSample> visible, Comparison<ProcessSample> sort, bool frozen)
    {
        var list = visible.ToList();
        if (!frozen)
        {
            list.Sort(sort);
            _rows.Clear();
            _rows.AddRange(list.Select(s => new ProcessRow { Sample = s }));
            return;
        }
        var fresh = new Dictionary<(int, long), ProcessSample>();
        foreach (var s in list) fresh[(s.Pid, s.Started)] = s;
        foreach (var row in _rows)
        {
            if (fresh.Remove(row.Key, out var s)) row.Sample = s;
            else row.Gone = true;
        }
        var added = fresh.Values.ToList();
        added.Sort(sort);
        _rows.AddRange(added.Select(s => new ProcessRow { Sample = s }));
    }
}

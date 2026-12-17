namespace DesktopPet.Core.Features.Memory;

/// <summary>一個程式（同一個執行檔的所有行程）。</summary>
public sealed class AppGroup
{
    /// <summary>分組的 key：執行檔路徑（小寫）；讀不到路徑時 <c>name:</c>＋行程名稱。面板用它指定要結束哪一組。</summary>
    public required string Key { get; init; }
    /// <summary>給人看的名字（檔案描述，沒有就是行程名稱）。</summary>
    public required string Title { get; init; }
    /// <summary>行程名稱（例如 <c>chrome</c>）。</summary>
    public required string Name { get; init; }
    public string? Path { get; init; }
    /// <summary>行程，記憶體由大到小。</summary>
    public required IReadOnlyList<ProcessSample> Processes { get; init; }
    public long Bytes { get; init; }
    /// <summary>每個行程的數字都是私人工作集（false = 有些是估的，顯示「約」）。</summary>
    public bool Exact { get; init; }
    /// <summary>看得到的視窗加起來幾個。</summary>
    public int Windows { get; init; }
    /// <summary>可以結束的行程（整組結束只動這些）。</summary>
    public required IReadOnlyList<ProcessSample> Endable { get; init; }
    /// <summary>整組都不能結束的原因（有任何一個可以結束 = null）。</summary>
    public string? WhyNot { get; init; }
    /// <summary>可以結束的行程用掉的記憶體（結束之後大約空出多少）。</summary>
    public long EndableBytes => Endable.Sum(p => p.Bytes);
}

/// <summary>把行程清單合併成「程式」：同一個執行檔路徑算同一個（同名但不同位置的分開，例如兩個版本的 Python）。</summary>
public static class MemoryGroups
{
    public static string KeyOf(ProcessSample p)
        => !string.IsNullOrEmpty(p.Path) ? p.Path.Trim().ToLowerInvariant() : "name:" + p.Name.ToLowerInvariant();

    /// <summary>合併、加總，依記憶體由大到小排。</summary>
    public static List<AppGroup> Group(IEnumerable<ProcessSample> processes, int selfPid)
    {
        var result = new List<AppGroup>();
        foreach (var g in processes.GroupBy(KeyOf))
        {
            var list = g.OrderByDescending(p => p.Bytes).ToList();
            var first = list[0];
            var endable = list.Where(p => EndPolicy.CanEnd(p, selfPid)).ToList();
            var title = list.Select(p => p.Description?.Trim()).FirstOrDefault(d => !string.IsNullOrEmpty(d)) ?? first.Name;
            result.Add(new AppGroup
            {
                Key = g.Key,
                Title = title,
                Name = first.Name,
                Path = first.Path,
                Processes = list,
                Bytes = list.Sum(p => p.Bytes),
                Exact = list.All(p => p.Exact),
                Windows = list.Sum(p => p.Windows),
                Endable = endable,
                WhyNot = endable.Count > 0 ? null : EndPolicy.WhyNot(first, selfPid),
            });
        }
        result.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return result;
    }

    /// <summary>寵物叫你時說的話：「記憶體用了 88%，最多的是 Google Chrome（10.2 GB）」。</summary>
    public static string Summary(MemoryStatus s, IReadOnlyList<AppGroup> top)
        => $"記憶體用了 {MemoryText.Percent(s.Percent)}"
           + (top.Count > 0 ? $"，最多的是 {top[0].Title}（{MemoryText.Size(top[0].Bytes)}）" : "");

    /// <summary>小卡的詳細內容：總量與前幾名。</summary>
    public static string Detail(MemoryStatus s, IReadOnlyList<AppGroup> groups, int count = 5)
    {
        var lines = new List<string>
        {
            $"已用 {MemoryText.Size(s.Used)} / {MemoryText.Size(s.Total)}（{MemoryText.Percent(s.Percent)}），還有 {MemoryText.Size(s.Available)} 可用。",
            "",
            "用最多記憶體的程式：",
        };
        foreach (var g in groups.Take(count))
            lines.Add($"・{g.Title}：{(g.Exact ? "" : "約 ")}{MemoryText.Size(g.Bytes)}" + (g.Processes.Count > 1 ? $"（{g.Processes.Count} 個）" : ""));
        lines.Add("");
        lines.Add("按「看記憶體」可以看全部、結束不用的程式。");
        return string.Join("\n", lines);
    }
}

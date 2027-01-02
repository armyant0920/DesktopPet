using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DesktopPet.Core.Features.Files;

/// <summary>一組內容完全一樣的檔案。</summary>
public sealed record DuplicateGroup(string Hash, long Size, IReadOnlyList<FileEntry> Files)
{
    /// <summary>只留一個時可以省下的空間。</summary>
    public long Wasted => Size * (Files.Count - 1);
}

public enum KeepRule
{
    /// <summary>修改時間最早的（通常是原始檔）。</summary>
    Oldest,
    Newest,
    /// <summary>路徑最短的（放在最上層、名字最短）。</summary>
    ShortestPath,
}

/// <summary>找重複時的進度。</summary>
public readonly record struct DuplicateProgress(string Stage, long DoneBytes, long TotalBytes, int DoneFiles, int TotalFiles);

/// <summary>找重複的結果。</summary>
public sealed record DuplicateResult(IReadOnlyList<DuplicateGroup> Groups, int Scanned, IReadOnlyList<(string Path, string Error)> Errors)
{
    public long Wasted => Groups.Sum(g => g.Wasted);
}

/// <summary>
/// 找內容一樣的檔案（檔名不同也找得到）：
/// <list type="number">
/// <item>大小不同的一定不一樣：先依大小分組，只有一個的跳過</item>
/// <item>同樣大小的讀開頭 64 KB 比雜湊，不一樣的跳過</item>
/// <item>還一樣的才算整個檔案的 SHA-256；一樣 = 重複</item>
/// </list>
/// 讀不到的檔案（被鎖住、沒權限）記在 <see cref="DuplicateResult.Errors"/>，其他照常。
/// </summary>
public static class DuplicateFinder
{
    public const int HeadBytes = 64 * 1024;

    /// <param name="minSize">小於這個大小的不比（0 位元組的空檔案預設不算）。</param>
    public static DuplicateResult Find(IReadOnlyList<FileEntry> files, long minSize = 1,
        IProgress<DuplicateProgress>? progress = null, CancellationToken cancel = default)
    {
        var errors = new List<(string, string)>();
        var bySize = files.Where(f => f.Size >= minSize)
            .GroupBy(f => f.Size)
            .Where(g => g.Count() > 1)
            .ToList();

        // 第二步：開頭
        var headCandidates = bySize.SelectMany(g => g).ToList();
        long headTotal = headCandidates.Sum(f => Math.Min(f.Size, HeadBytes));
        long headDone = 0;
        int count = 0;
        var byHead = new List<List<FileEntry>>();
        foreach (var g in bySize)
        {
            var heads = new Dictionary<string, List<FileEntry>>();
            foreach (var f in g)
            {
                cancel.ThrowIfCancellationRequested();
                var h = Hash(f.Path, HeadBytes, cancel, out var error);
                headDone += Math.Min(f.Size, HeadBytes);
                progress?.Report(new DuplicateProgress("比對開頭", headDone, headTotal, ++count, headCandidates.Count));
                if (h == null) { errors.Add((f.Path, error!)); continue; }
                if (!heads.TryGetValue(h, out var list)) heads[h] = list = new();
                list.Add(f);
            }
            byHead.AddRange(heads.Values.Where(l => l.Count > 1));
        }

        // 第三步：整個檔案（小於 64 KB 的開頭就是整個檔案，不用再讀）
        var fullCandidates = byHead.Where(l => l[0].Size > HeadBytes).SelectMany(l => l).ToList();
        long fullTotal = fullCandidates.Sum(f => f.Size), fullDone = 0;
        count = 0;
        var groups = new List<DuplicateGroup>();
        foreach (var l in byHead)
        {
            if (l[0].Size <= HeadBytes)
            {
                groups.Add(new DuplicateGroup(Hash(l[0].Path, HeadBytes, cancel, out _) ?? "", l[0].Size, Order(l)));
                continue;
            }
            var full = new Dictionary<string, List<FileEntry>>();
            foreach (var f in l)
            {
                cancel.ThrowIfCancellationRequested();
                var h = Hash(f.Path, long.MaxValue, cancel, out var error, p => progress?.Report(
                    new DuplicateProgress("比對整個檔案", fullDone + p, fullTotal, count + 1, fullCandidates.Count)));
                fullDone += f.Size;
                count++;
                if (h == null) { errors.Add((f.Path, error!)); continue; }
                if (!full.TryGetValue(h, out var list)) full[h] = list = new();
                list.Add(f);
            }
            groups.AddRange(full.Where(kv => kv.Value.Count > 1).Select(kv => new DuplicateGroup(kv.Key, l[0].Size, Order(kv.Value))));
        }
        groups.Sort((a, b) => b.Wasted != a.Wasted ? b.Wasted.CompareTo(a.Wasted) : RenamePlan.NaturalCompare(a.Files[0].Path, b.Files[0].Path));
        return new DuplicateResult(groups, files.Count, errors);
    }

    private static List<FileEntry> Order(IEnumerable<FileEntry> files)
        => files.OrderBy(f => f.Path, Comparer<string>.Create(RenamePlan.NaturalCompare)).ToList();

    /// <summary>檔案前 <paramref name="limit"/> 位元組的 SHA-256（十六進位）；讀不到 = null。</summary>
    public static string? Hash(string path, long limit, CancellationToken cancel, out string? error, Action<long>? onProgress = null)
    {
        error = null;
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            long total = 0, lastReport = 0;
            while (total < limit)
            {
                cancel.ThrowIfCancellationRequested();
                int want = (int)Math.Min(buf.Length, limit - total);
                int n = s.Read(buf, 0, want);
                if (n <= 0) break;
                sha.AppendData(buf, 0, n);
                total += n;
                if (onProgress != null && total - lastReport >= 8 << 20) { onProgress(total); lastReport = total; }
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (UnauthorizedAccessException) { error = "沒有權限"; }
        catch (IOException ex) { error = ex.Message; }
        return null;
    }

    /// <summary>每組要留哪一個。</summary>
    public static FileEntry PickKeep(DuplicateGroup group, KeepRule rule) => rule switch
    {
        KeepRule.Newest => group.Files.OrderByDescending(f => f.Modified).ThenBy(f => f.Path.Length).First(),
        KeepRule.ShortestPath => group.Files.OrderBy(f => f.Path.Length).ThenBy(f => f.Modified).First(),
        _ => group.Files.OrderBy(f => f.Modified).ThenBy(f => f.Path.Length).First(),
    };

    /// <summary>
    /// 要移走的檔案 → 移到哪裡：<c>選的資料夾\重複的檔案\原本的子資料夾\檔名</c>；
    /// 那裡已經有同名的（或這次另一個也要放那裡）就加「 (2)」。
    /// </summary>
    public static List<(string From, string To)> PlanMoves(string root, IEnumerable<string> paths, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        var target = Path.Combine(Path.GetFullPath(root), FolderScan.DuplicatesFolder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, string)>();
        foreach (var p in paths)
        {
            var rel = Path.GetRelativePath(root, p);
            if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) rel = Path.GetFileName(p);
            var to = Path.Combine(target, rel);
            var dir = Path.GetDirectoryName(to)!;
            var stem = Path.GetFileNameWithoutExtension(to);
            var ext = Path.GetExtension(to);
            for (int n = 2; used.Contains(to) || exists(to); n++)
                to = Path.Combine(dir, $"{stem} ({n}){ext}");
            used.Add(to);
            result.Add((p, to));
        }
        return result;
    }

    /// <summary>移走之前的檢查：每組至少要留一個。</summary>
    public static string? Problem(IReadOnlyList<DuplicateGroup> groups, ISet<string> remove)
    {
        int all = groups.Count(g => g.Files.All(f => remove.Contains(f.Path)));
        return all > 0 ? $"有 {all} 組全部都勾了，每組至少要留一個" : null;
    }

    /// <summary>清單（CSV，Excel 打得開：UTF-8 有 BOM）。</summary>
    public static string Csv(IReadOnlyList<DuplicateGroup> groups, Func<string, bool>? keep = null)
    {
        var sb = new StringBuilder("\uFEFF組,大小,修改時間,處理,路徑,SHA-256\r\n");
        for (int i = 0; i < groups.Count; i++)
            foreach (var f in groups[i].Files)
                sb.Append(i + 1).Append(',').Append(f.Size).Append(',')
                  .Append(f.Modified.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(keep == null ? "" : keep(f.Path) ? "保留" : "移走").Append(',')
                  .Append(CsvField(f.Path)).Append(',').Append(groups[i].Hash).Append("\r\n");
        return sb.ToString();
    }

    private static string CsvField(string s)
    {
        // 開頭是 = + - @ 的欄位在 Excel 會被當成公式
        if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

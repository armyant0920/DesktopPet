using System.IO.Enumeration;

namespace DesktopPet.Core.Features;

/// <summary>搜尋結果。</summary>
public sealed record FileHit(string Path, string Name, bool IsDirectory, DateTime Modified, long Size, int Score);

/// <summary>
/// 輕量的檔名索引：掃描幾個常用資料夾（桌面、文件、下載…），只記檔名，
/// 搜尋時在記憶體裡比對，打字即時出結果。不依賴 Windows Search 服務。
/// 執行緒安全：Build() 可在背景執行，Search() 隨時可呼叫（用的是上一次完成的索引）。
/// </summary>
public sealed class FileIndex
{
    /// <summary>掃描時跳過的資料夾名稱（體積大又很少需要找的）。</summary>
    public static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".svn", ".hg", ".vs", ".idea", "bin", "obj", "__pycache__", ".venv", "venv",
        "$RECYCLE.BIN", "System Volume Information", "AppData", ".nuget", ".cache", "packages",
    };

    private sealed class Snapshot
    {
        public string[] Dirs = Array.Empty<string>();
        public Entry[] Entries = Array.Empty<Entry>();
        public DateTime BuiltAt;
    }

    private readonly record struct Entry(int Dir, string Name, bool IsDirectory, long ModifiedTicks, long Size);

    private volatile Snapshot _snap = new();
    private int _building;

    public int MaxEntries { get; set; } = 300_000;
    public int Count => _snap.Entries.Length;
    public DateTime BuiltAt => _snap.BuiltAt;
    public bool IsBuilding => Volatile.Read(ref _building) != 0;

    /// <summary>掃描資料夾建立新索引（會取代舊的）。同時只會有一個在跑。</summary>
    public bool Build(IEnumerable<string> roots, CancellationToken cancel = default)
    {
        if (Interlocked.Exchange(ref _building, 1) != 0) return false;
        try
        {
            var dirs = new List<string>();
            var dirIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<Entry>();
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            foreach (var full in DistinctRoots(roots))
            {
                var e = new FileSystemEnumerable<(string Dir, string Name, bool IsDir, long Ticks, long Size)>(
                    full,
                    (ref FileSystemEntry x) => (x.Directory.ToString(), x.FileName.ToString(), x.IsDirectory, x.LastWriteTimeUtc.UtcTicks, x.Length),
                    options)
                {
                    ShouldRecursePredicate = (ref FileSystemEntry x) => !SkipFolders.Contains(x.FileName.ToString()),
                };
                foreach (var (dir, name, isDir, ticks, size) in e)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!dirIndex.TryGetValue(dir, out int di))
                    {
                        di = dirs.Count;
                        dirs.Add(dir);
                        dirIndex[dir] = di;
                    }
                    entries.Add(new Entry(di, name, isDir, ticks, isDir ? 0 : size));
                    if (entries.Count >= MaxEntries) break;
                }
                if (entries.Count >= MaxEntries) break;
            }
            _snap = new Snapshot { Dirs = dirs.ToArray(), Entries = entries.ToArray(), BuiltAt = DateTime.Now };
            return true;
        }
        finally { Volatile.Write(ref _building, 0); }
    }

    /// <summary>
    /// 整理要掃描的根資料夾：去掉不存在的、重複的，以及位在其他根資料夾裡面的
    /// （例如「文件」被 OneDrive 重新導向到 OneDrive 資料夾裡時，不要掃兩次）。
    /// </summary>
    public static List<string> DistinctRoots(IEnumerable<string> roots)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var list = roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.Where(r => !list.Any(o => !ReferenceEquals(o, r)
            && r.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>
    /// 搜尋：空白分隔多個關鍵字，全部都要出現在檔名裡（不分大小寫）。
    /// 以「.pdf」這種形式的關鍵字只比對副檔名。排序：完全相同 → 開頭相同 → 包含；同分時新的檔案優先。
    /// </summary>
    public List<FileHit> Search(string query, int limit = 100)
    {
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<FileHit>();
        if (tokens.Length == 0) return result;
        var exts = tokens.Where(t => t.Length > 1 && t[0] == '.' && t.IndexOf('.', 1) < 0).ToArray();
        var words = tokens.Except(exts).ToArray();
        var snap = _snap;
        var scored = new List<(int Score, long Ticks, int Index)>();
        for (int i = 0; i < snap.Entries.Length; i++)
        {
            var e = snap.Entries[i];
            if (exts.Length > 0 && (e.IsDirectory || !exts.Any(x => e.Name.EndsWith(x, StringComparison.OrdinalIgnoreCase)))) continue;
            int score = 0;
            bool ok = true;
            foreach (var w in words)
            {
                int at = e.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                if (at < 0) { ok = false; break; }
                if (at == 0) score += e.Name.Length == w.Length || Path.GetFileNameWithoutExtension(e.Name).Length == w.Length ? 30 : 15;
                else if (!char.IsLetterOrDigit(e.Name[at - 1])) score += 8; // 單字的開頭
                else score += 2;
            }
            if (!ok) continue;
            if (e.IsDirectory) score += 3;
            scored.Add((score, e.ModifiedTicks, i));
        }
        foreach (var (score, ticks, i) in scored.OrderByDescending(s => s.Score).ThenByDescending(s => s.Ticks).Take(limit))
        {
            var e = snap.Entries[i];
            result.Add(new FileHit(Path.Combine(snap.Dirs[e.Dir], e.Name), e.Name, e.IsDirectory,
                new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(), e.Size, score));
        }
        return result;
    }
}

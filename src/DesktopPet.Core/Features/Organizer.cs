using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopPet.Core.Features;

/// <summary>一筆預定的搬移。</summary>
public sealed record PlannedMove(string Source, string TargetFolder, string Category, bool IsDirectory)
{
    public string Name => Path.GetFileName(Source);
}

public sealed class OrganizeOptions
{
    /// <summary>整理後的根資料夾（例如 桌面\桌面收納）。</summary>
    public string TargetRoot { get; set; } = "";
    public bool IncludeFolders { get; set; }
    public bool IncludeShortcuts { get; set; }
    public IReadOnlyList<FileCategory> Categories { get; set; } = FileCategories.Default;
}

/// <summary>搬移紀錄：用來復原。存成 JSON。</summary>
public sealed class MoveJournal
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Title { get; set; } = "";
    public string TargetRoot { get; set; } = "";
    public List<MoveRecord> Moves { get; set; } = new();
    public List<MoveFailure> Failed { get; set; } = new();
    public bool Undone { get; set; }

    [JsonIgnore] public string? FilePath { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        FilePath = path;
    }

    public static MoveJournal? Load(string path)
    {
        try
        {
            var j = JsonSerializer.Deserialize<MoveJournal>(File.ReadAllText(path), Json);
            if (j != null) j.FilePath = path;
            return j;
        }
        catch { return null; }
    }

    /// <summary>資料夾裡最新、還沒復原的紀錄。</summary>
    public static MoveJournal? Latest(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        foreach (var f in Directory.GetFiles(dir, "*.json").OrderByDescending(f => f, StringComparer.Ordinal))
            if (Load(f) is { Undone: false, Moves.Count: > 0 } j) return j;
        return null;
    }
}

public sealed record MoveRecord(string From, string To, bool IsDirectory);
public sealed record MoveFailure(string Path, string Reason);

public sealed record UndoResult(int Restored, List<MoveFailure> Failed);

/// <summary>
/// 整理檔案：先產生「計畫」給使用者確認，再執行；每次執行都寫一份紀錄，可以完整復原。
/// 絕對不刪除任何檔案，同名檔案會自動改名（「報告 (2).docx」）。
/// </summary>
public static class Organizer
{
    /// <summary>就算沒有隱藏屬性也絕對不動的系統檔。</summary>
    private static readonly HashSet<string> SystemFiles = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", ".DS_Store" };

    /// <summary>規劃整理某個資料夾（通常是桌面）最上層的項目。</summary>
    public static List<PlannedMove> PlanFolder(string folder, OrganizeOptions o)
    {
        var plan = new List<PlannedMove>();
        if (!Directory.Exists(folder)) return plan;
        string target = Path.GetFullPath(o.TargetRoot);
        foreach (var path in Directory.EnumerateFileSystemEntries(folder))
        {
            var full = Path.GetFullPath(path);
            if (IsSameOrInside(full, target) || IsSameOrInside(target, full)) continue;
            FileAttributes attr;
            try { attr = File.GetAttributes(full); } catch { continue; }
            if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            if (SystemFiles.Contains(Path.GetFileName(full))) continue;
            bool dir = (attr & FileAttributes.Directory) != 0;
            if (dir && !o.IncludeFolders) continue;
            if (!dir && FileCategories.IsShortcut(full) && !o.IncludeShortcuts) continue;
            string cat = FileCategories.Classify(full, dir, o.Categories);
            plan.Add(new PlannedMove(full, Path.Combine(target, cat), cat, dir));
        }
        return plan.OrderBy(m => m.Category, StringComparer.Ordinal).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>規劃任意檔案（例如拖曳給寵物的檔案）。</summary>
    public static List<PlannedMove> PlanItems(IEnumerable<string> paths, OrganizeOptions o)
    {
        string target = Path.GetFullPath(o.TargetRoot);
        var plan = new List<PlannedMove>();
        foreach (var p in paths)
        {
            var full = Path.GetFullPath(p);
            bool dir = Directory.Exists(full);
            if (!dir && !File.Exists(full)) continue;
            if (IsSameOrInside(full, target) || IsSameOrInside(target, full)) continue;
            string cat = FileCategories.Classify(full, dir, o.Categories);
            var folder = Path.Combine(target, cat);
            // 已經在正確的分類資料夾裡了
            if (string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase)) continue;
            plan.Add(new PlannedMove(full, folder, cat, dir));
        }
        return plan;
    }

    /// <summary>執行搬移，回傳紀錄（呼叫端負責存檔）。</summary>
    public static MoveJournal Execute(IEnumerable<PlannedMove> plan, string title, string targetRoot)
    {
        var j = new MoveJournal { Title = title, TargetRoot = Path.GetFullPath(targetRoot) };
        foreach (var m in plan)
        {
            try
            {
                if (!m.IsDirectory && !File.Exists(m.Source) || m.IsDirectory && !Directory.Exists(m.Source))
                {
                    j.Failed.Add(new MoveFailure(m.Source, "找不到檔案（可能已被移動或刪除）"));
                    continue;
                }
                Directory.CreateDirectory(m.TargetFolder);
                var dest = UniquePath(Path.Combine(m.TargetFolder, Path.GetFileName(m.Source)));
                if (m.IsDirectory)
                {
                    if (!SameVolume(m.Source, dest))
                    {
                        j.Failed.Add(new MoveFailure(m.Source, "資料夾不在同一個磁碟，略過"));
                        continue;
                    }
                    Directory.Move(m.Source, dest);
                }
                else File.Move(m.Source, dest);
                j.Moves.Add(new MoveRecord(m.Source, dest, m.IsDirectory));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                j.Failed.Add(new MoveFailure(m.Source, ex is UnauthorizedAccessException ? "沒有權限" : ex.Message));
            }
        }
        return j;
    }

    /// <summary>把一份紀錄裡的檔案全部搬回原處。</summary>
    public static UndoResult Undo(MoveJournal j)
    {
        int ok = 0;
        var failed = new List<MoveFailure>();
        for (int i = j.Moves.Count - 1; i >= 0; i--)
        {
            var m = j.Moves[i];
            try
            {
                bool exists = m.IsDirectory ? Directory.Exists(m.To) : File.Exists(m.To);
                if (!exists) { failed.Add(new MoveFailure(m.To, "已經不在整理後的位置")); continue; }
                if (File.Exists(m.From) || Directory.Exists(m.From)) { failed.Add(new MoveFailure(m.From, "原位置已經有同名的檔案")); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(m.From)!);
                if (m.IsDirectory) Directory.Move(m.To, m.From);
                else File.Move(m.To, m.From);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(new MoveFailure(m.To, ex.Message));
            }
        }
        // 清掉變空的分類資料夾（只刪空的，裡面有東西就留著）
        foreach (var dir in j.Moves.Select(m => Path.GetDirectoryName(m.To)!).Distinct(StringComparer.OrdinalIgnoreCase).Append(j.TargetRoot))
            DeleteIfEmpty(dir);
        j.Undone = true;
        if (j.FilePath != null) j.Save(j.FilePath);
        return new UndoResult(ok, failed);
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    private static void DeleteIfEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        var p = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var f = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(p, f, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameVolume(string a, string b)
        => string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}

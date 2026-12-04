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

    /// <summary>
    /// 規劃整理某個資料夾（通常是桌面）最上層的項目。
    /// <see cref="OrganizeOptions.TargetRoot"/> 和資料夾相同時是「就地整理」：分類資料夾建在同一個資料夾裡。
    /// </summary>
    public static List<PlannedMove> PlanFolder(string folder, OrganizeOptions o)
    {
        var plan = new List<PlannedMove>();
        if (!Directory.Exists(folder)) return plan;
        string target = Path.GetFullPath(o.TargetRoot);
        bool inPlace = SamePath(Path.GetFullPath(folder), target);
        foreach (var path in Directory.EnumerateFileSystemEntries(folder))
        {
            var full = Path.GetFullPath(path);
            if (inPlace ? IsCategoryFolder(full, target, o.Categories) : IsSameOrInside(full, target) || IsSameOrInside(target, full)) continue;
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
            // 目的地本身、包含目的地的資料夾、分類資料夾本身：不動
            if (IsSameOrInside(target, full) || IsCategoryFolder(full, target, o.Categories)) continue;
            string cat = FileCategories.Classify(full, dir, o.Categories);
            var folder = Path.Combine(target, cat);
            // 已經在正確的分類資料夾裡了
            if (IsSameOrInside(full, folder)) continue;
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
        // 清掉變空的分類資料夾（只刪空的，裡面有東西就留著）。
        // 就地整理時，根資料夾是使用者原本的資料夾：絕對不刪。
        var dirs = j.Moves.Select(m => Path.GetDirectoryName(m.To)!).ToList();
        if (!j.Moves.Any(m => SamePath(Path.GetDirectoryName(m.From) ?? "", j.TargetRoot))) dirs.Add(j.TargetRoot);
        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (j.Moves.Any(m => SamePath(m.From, dir) || IsSameOrInside(Path.GetDirectoryName(m.From) ?? "", dir))) continue;
            DeleteIfEmpty(dir);
        }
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

    /// <summary>所有可能的分類資料夾名稱（含「資料夾」「其他」）。</summary>
    public static IEnumerable<string> CategoryNames(IReadOnlyList<FileCategory> categories)
        => categories.Select(c => c.Name).Append(FileCategories.Folders).Append(FileCategories.Others);

    /// <summary>是不是 target 底下的分類資料夾本身（例如「文件\圖片」）。</summary>
    private static bool IsCategoryFolder(string full, string target, IReadOnlyList<FileCategory> categories)
        => SamePath(Path.GetDirectoryName(full) ?? "", target)
            && Directory.Exists(full)
            && CategoryNames(categories).Contains(Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), StringComparer.OrdinalIgnoreCase);

    private static bool SamePath(string a, string b)
        => string.Equals(a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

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

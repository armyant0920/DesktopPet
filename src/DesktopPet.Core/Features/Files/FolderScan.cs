using System.IO.Enumeration;

namespace DesktopPet.Core.Features.Files;

/// <summary>資料夾裡的一個檔案（整理檔案用）。</summary>
public sealed record FileEntry(string Path, long Size, DateTime Modified, DateTime Created)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
}

/// <summary>
/// 列出要整理的檔案：跳過隱藏／系統檔（desktop.ini、Thumbs.db）、捷徑式的資料夾連結（不跟進去），
/// 也跳過整理檔案自己用的資料夾（「重複的檔案」）和改名到一半的暫時檔。
/// </summary>
public static class FolderScan
{
    /// <summary>重複的檔案移到這個資料夾（在選的資料夾裡面）。</summary>
    public const string DuplicatesFolder = "重複的檔案";

    /// <summary>改名時的暫時檔名開頭（兩段式改名的第一段）。</summary>
    public const string TempPrefix = ".dprn-";

    public static List<FileEntry> List(string root, bool recursive, CancellationToken cancel = default)
    {
        var result = new List<FileEntry>();
        if (!System.IO.Directory.Exists(root)) return result;
        var skip = System.IO.Path.Combine(System.IO.Path.GetFullPath(root), DuplicatesFolder);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };
        var pending = new Stack<string>();
        pending.Push(System.IO.Path.GetFullPath(root));
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            IEnumerable<(string Path, bool IsDir, long Size, DateTime Modified, DateTime Created)> items;
            try
            {
                items = new FileSystemEnumerable<(string, bool, long, DateTime, DateTime)>(dir,
                    (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory, e.Length,
                        e.LastWriteTimeUtc.LocalDateTime, e.CreationTimeUtc.LocalDateTime), options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var subdirs = new List<string>();
            foreach (var x in items)
            {
                if (x.IsDir)
                {
                    if (recursive && !string.Equals(x.Path, skip, StringComparison.OrdinalIgnoreCase)) subdirs.Add(x.Path);
                    continue;
                }
                if (System.IO.Path.GetFileName(x.Path).StartsWith(TempPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new FileEntry(x.Path, x.Size, x.Modified, x.Created));
            }
            // 倒著推進去，讓子資料夾依名稱順序處理
            subdirs.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = subdirs.Count - 1; i >= 0; i--) pending.Push(subdirs[i]);
        }
        return result;
    }

    /// <summary>相對於選的資料夾的路徑（給人看）；同一層 = ""。</summary>
    public static string Relative(string root, string path)
    {
        var rel = System.IO.Path.GetRelativePath(root, path);
        return rel == "." ? "" : rel;
    }
}

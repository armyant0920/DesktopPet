namespace DesktopPet.Core.Features.Flows;

/// <summary>
/// 流程和資料夾的關係：住在資料夾裡的寵物是那個資料夾的管家，
/// 和牠的資料夾有關的流程（盯著這個資料夾、或步驟在這個資料夾裡執行）交給牠負責。
/// </summary>
public static class FlowFolders
{
    /// <summary>比較用的路徑：展開環境變數、完整路徑、去掉結尾的斜線。看不懂的路徑 = 空字串。</summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
            var root = Path.GetPathRoot(full) ?? "";
            return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }

    /// <summary>是不是同一個資料夾（不分大小寫，Windows 的路徑本來就不分）。</summary>
    public static bool Same(string? a, string? b)
    {
        var x = Normalize(a);
        return x.Length > 0 && string.Equals(x, Normalize(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>流程和這個資料夾有關：盯著它，或有步驟在它裡面執行。</summary>
    public static bool IsAbout(FlowDefinition f, string? folder)
    {
        if (Normalize(folder).Length == 0) return false;
        if (f.Trigger.Kind == FlowTriggerKind.Folder && Same(f.Trigger.Folder, folder)) return true;
        return f.Steps.Any(s => Same(s.Folder, folder));
    }
}

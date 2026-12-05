namespace DesktopPet.Core.Features.Jobs;

/// <summary>
/// 跑指令之前的檢查（純 .NET、讀檔案，不呼叫 Windows API）：
/// 程式是不是「有視窗的程式」（例如 Excel：不會自己結束，不適合交給寵物等它跑完）、
/// 指令的第一個字在 PATH 裡找不找得到（例如沒裝 Python 時的 <c>python</c>）。
/// </summary>
public static class Executables
{
    public enum Kind { Unknown, Gui, Console }

    /// <summary>讀 .exe 的檔頭（PE 的 Subsystem）：有視窗的程式／主控台程式；看不懂 = Unknown。</summary>
    public static Kind KindOf(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var head = new byte[4096];
            int n = f.Read(head, 0, head.Length);
            return KindOf(head.AsSpan(0, n));
        }
        catch { return Kind.Unknown; }
    }

    public static Kind KindOf(ReadOnlySpan<byte> head)
    {
        if (head.Length < 0x40 || head[0] != (byte)'M' || head[1] != (byte)'Z') return Kind.Unknown;
        int pe = BitConverter.ToInt32(head.Slice(0x3C, 4));
        // PE 簽名（4）+ COFF 檔頭（20）+ 選用檔頭裡 Subsystem 的位置（68，PE32 和 PE32+ 一樣）
        int sub = pe + 24 + 68;
        if (pe <= 0 || sub + 2 > head.Length) return Kind.Unknown;
        if (head[pe] != (byte)'P' || head[pe + 1] != (byte)'E' || head[pe + 2] != 0 || head[pe + 3] != 0) return Kind.Unknown;
        return BitConverter.ToUInt16(head.Slice(sub, 2)) switch
        {
            2 => Kind.Gui,      // IMAGE_SUBSYSTEM_WINDOWS_GUI
            3 => Kind.Console,  // IMAGE_SUBSYSTEM_WINDOWS_CUI
            _ => Kind.Unknown,
        };
    }

    /// <summary>
    /// 指令的第一個字（程式）：去掉引號；<c>"C:\a b\x.exe" --y</c> → <c>C:\a b\x.exe</c>、<c>python x.py</c> → <c>python</c>。
    /// </summary>
    public static string FirstWord(string command)
    {
        var s = command.TrimStart();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            return end < 0 ? s[1..] : s[1..end];
        }
        int i = 0;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('&' or '|' or '<' or '>' or '(')) i++;
        return s[..i];
    }

    /// <summary>cmd 內建的指令（不是一個程式檔，不用在 PATH 裡找）。</summary>
    public static readonly HashSet<string> CmdBuiltins = new(StringComparer.OrdinalIgnoreCase)
    {
        "assoc", "break", "call", "cd", "chdir", "cls", "color", "copy", "date", "del", "dir", "echo", "endlocal", "erase",
        "exit", "for", "ftype", "goto", "if", "md", "mkdir", "mklink", "move", "path", "pause", "popd", "prompt", "pushd",
        "rd", "rem", "ren", "rename", "rmdir", "set", "setlocal", "shift", "start", "time", "title", "type", "ver", "verify", "vol",
    };

    /// <summary>
    /// 在 <paramref name="path"/>（PATH 的格式）裡找程式，<paramref name="pathExt"/> 是可以省略的副檔名（PATHEXT）。
    /// 先找 <paramref name="workDir"/>（cmd 也會先找目前的資料夾）。找不到 = null。
    /// </summary>
    public static string? Find(string name, string? path, string? pathExt, string? workDir = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var exts = (pathExt ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var ext = Path.GetExtension(name);
        bool executableExt = ext.Length > 0 && exts.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));
        IEnumerable<string> Candidates(string full)
        {
            if (ext.Length > 0) yield return full;
            if (!executableExt) foreach (var e in exts) yield return full + e; // python3.11 → python3.11.exe
        }
        try
        {
            if (Path.IsPathRooted(name) || name.Contains('\\') || name.Contains('/'))
            {
                var full = Path.IsPathRooted(name) ? name : Path.Combine(workDir ?? Environment.CurrentDirectory, name);
                return Candidates(full).FirstOrDefault(File.Exists);
            }
            var dirs = new List<string>();
            if (!string.IsNullOrWhiteSpace(workDir)) dirs.Add(workDir);
            dirs.AddRange((path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim().Trim('"')));
            foreach (var d in dirs)
            {
                if (d.Length == 0) continue;
                foreach (var c in Candidates(Path.Combine(d, name)))
                    if (File.Exists(c)) return c;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Windows 10／11 在 WindowsApps 資料夾放的「Microsoft Store 捷徑」（例如沒裝 Python 時的 python.exe）：
    /// 檔案大小是 0，執行時只會叫你去商店安裝。
    /// </summary>
    public static bool IsStoreShortcut(string file)
    {
        try
        {
            return file.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && new FileInfo(file).Length == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// 給對話框的提醒（null = 沒問題）：有視窗的程式、找不到的程式、只有商店捷徑。
    /// </summary>
    public static string? Hint(string command, string? path, string? pathExt, string? workDir)
    {
        var first = FirstWord(command);
        if (first.Length == 0 || CmdBuiltins.Contains(first) || first.Contains('%')) return null;
        var found = Find(first, path, pathExt, workDir);
        if (found == null)
            return $"找不到「{first}」：可能沒有安裝，或裝了之後還沒重新開 DesktopPet（寵物用的是 DesktopPet 啟動時的 PATH）。";
        if (IsStoreShortcut(found))
            return $"「{first}」只找到 Microsoft Store 的捷徑，可能還沒安裝（執行時只會出現「請到商店安裝」的訊息）。";
        if (found.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && KindOf(found) == Kind.Gui)
            return $"「{Path.GetFileName(found)}」是有視窗的程式：寵物會一直等到你把它關掉才算跑完；"
                + "時間到或按停止時，有視窗的程式不會被關掉。這類程式自己打開比較方便。";
        return null;
    }
}

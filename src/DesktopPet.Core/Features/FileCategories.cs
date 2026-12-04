namespace DesktopPet.Core.Features;

/// <summary>檔案分類（依副檔名）。</summary>
public sealed record FileCategory(string Name, IReadOnlyList<string> Extensions)
{
    public bool Matches(string extension) => Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
}

public static class FileCategories
{
    /// <summary>資料夾整個搬移時用的分類名稱。</summary>
    public const string Folders = "資料夾";
    public const string Others = "其他";

    public static readonly IReadOnlyList<FileCategory> Default = new[]
    {
        new FileCategory("圖片", Ext("jpg jpeg png gif bmp webp heic heif tif tiff svg ico raw psd ai")),
        new FileCategory("文件", Ext("doc docx pdf txt md rtf odt pages log")),
        new FileCategory("試算表", Ext("xls xlsx xlsm xlsb csv ods numbers")),
        new FileCategory("簡報", Ext("ppt pptx pps ppsx odp key")),
        new FileCategory("壓縮檔", Ext("zip 7z rar tar gz tgz bz2 xz iso")),
        new FileCategory("安裝檔", Ext("exe msi msix appx appxbundle bat cmd ps1 reg")),
        new FileCategory("影音", Ext("mp4 mov avi mkv wmv webm mp3 wav flac aac m4a ogg wma")),
        new FileCategory("程式碼", Ext("cs py js ts tsx jsx java c cpp h hpp go rs rb php sql json xml yaml yml html css sh ipynb sln csproj")),
    };

    /// <summary>捷徑（預設留在桌面上）。</summary>
    public static readonly IReadOnlyList<string> Shortcuts = Ext("lnk url appref-ms");

    private static string[] Ext(string list) => list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => "." + e).ToArray();

    public static string Classify(string path, bool isDirectory, IReadOnlyList<FileCategory>? categories = null)
    {
        if (isDirectory) return Folders;
        var ext = Path.GetExtension(path);
        foreach (var c in categories ?? Default)
            if (c.Matches(ext)) return c.Name;
        return Others;
    }

    public static bool IsShortcut(string path) => Shortcuts.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}

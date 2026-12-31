using System.Text;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Features.Files;

public enum PreviewKind
{
    /// <summary>直接讀成圖片。</summary>
    Image,
    /// <summary>顯示開頭幾十行文字。</summary>
    Text,
    /// <summary>其他（影片、PDF、Office…）：用 Windows 的縮圖。</summary>
    Shell,
}

/// <summary>整理檔案視窗右邊的預覽：判斷要怎麼預覽、讀文字檔開頭。</summary>
public static class FilePreview
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".ico", ".tif", ".tiff" };

    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".conf", ".toml",
        ".html", ".htm", ".css", ".js", ".ts", ".cs", ".py", ".java", ".c", ".cpp", ".h", ".sql", ".bat", ".cmd",
        ".ps1", ".sh", ".srt", ".ass", ".vtt", ".reg",
    };

    /// <summary>圖片預覽最多讀多大（太大的改用 Windows 縮圖）。</summary>
    public const long MaxImageBytes = 64L << 20;

    public static PreviewKind KindOf(string path, long size)
    {
        var ext = Path.GetExtension(path);
        if (ImageExts.Contains(ext) && size <= MaxImageBytes) return PreviewKind.Image;
        if (TextExts.Contains(ext)) return PreviewKind.Text;
        return PreviewKind.Shell;
    }

    /// <summary>
    /// 文字檔的開頭：最多 <paramref name="maxBytes"/> 位元組、<paramref name="maxLines"/> 行。
    /// UTF-8（有沒有 BOM 都可以）、UTF-16（有 BOM），都不是就用 <paramref name="fallback"/>（繁中 Windows = Big5）。
    /// 有 NUL 字元的（其實是二進位檔）= null。
    /// </summary>
    public static string? ReadText(string path, Encoding? fallback = null, int maxBytes = 32 * 1024, int maxLines = 60)
    {
        byte[] buf;
        int n;
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            buf = new byte[maxBytes];
            n = 0;
            int r;
            while (n < buf.Length && (r = s.Read(buf, n, buf.Length - n)) > 0) n += r;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return Decode(buf.AsSpan(0, n), fallback ?? OutputLines.DefaultFallback(), maxLines);
    }

    public static string? Decode(ReadOnlySpan<byte> bytes, Encoding fallback, int maxLines = 60)
    {
        string text;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) text = Encoding.Unicode.GetString(bytes[2..]);
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) text = Encoding.BigEndianUnicode.GetString(bytes[2..]);
        else
        {
            if (bytes.IndexOf((byte)0) >= 0) return null;
            // 截在一個字的中間時 UTF-8 會不合法：去掉最後幾個位元組再判斷
            var cut = bytes;
            int lead = cut.Length - 1, back = 0;
            while (lead >= 0 && back < 3 && (cut[lead] & 0xC0) == 0x80) { lead--; back++; }
            if (lead >= 0 && cut[lead] >= 0xC0)
            {
                int need = cut[lead] >= 0xF0 ? 4 : cut[lead] >= 0xE0 ? 3 : 2;
                if (cut.Length - lead < need) cut = cut[..lead];
            }
            text = OutputLines.Decode(cut.ToArray(), fallback);
        }
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var shown = string.Join(Environment.NewLine, lines.Take(maxLines));
        return lines.Length > maxLines ? shown + Environment.NewLine + "…" : shown;
    }
}

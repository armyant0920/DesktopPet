using System.Globalization;
using System.Text;

namespace DesktopPet.Core.Features.Files;

/// <summary>
/// 讀 JPEG 照片的拍攝時間（EXIF 的 DateTimeOriginal，沒有就用 DateTime）。只讀檔案開頭，不依賴任何套件。
/// 不是 JPEG、沒有 EXIF、格式壞掉 = null（改用檔案的修改時間）。
/// </summary>
public static class ExifDate
{
    private const int MaxRead = 256 * 1024;

    public static DateTime? Read(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            return Read(s);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static DateTime? Read(Stream s)
    {
        var buf = new byte[MaxRead];
        int n = 0, r;
        while (n < buf.Length && (r = s.Read(buf, n, buf.Length - n)) > 0) n += r;
        return Parse(buf.AsSpan(0, n));
    }

    public static DateTime? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return null;
        int p = 2;
        while (p + 4 <= d.Length)
        {
            if (d[p] != 0xFF) return null;
            byte marker = d[p + 1];
            if (marker == 0xD9 || marker == 0xDA) return null; // 影像開始了，前面沒有 EXIF
            int len = (d[p + 2] << 8) | d[p + 3];
            if (len < 2) return null;
            int body = p + 4, end = p + 2 + len;
            if (marker == 0xE1 && end <= d.Length && len >= 8
                && d.Slice(body, 6).SequenceEqual("Exif\0\0"u8))
                return ParseTiff(d.Slice(body + 6, end - body - 6));
            p = end;
        }
        return null;
    }

    private static DateTime? ParseTiff(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8) return null;
        bool little;
        if (t[0] == 'I' && t[1] == 'I') little = true;
        else if (t[0] == 'M' && t[1] == 'M') little = false;
        else return null;
        int ifd0 = (int)U32(t, 4, little);
        DateTime? fallback = null;
        int exifIfd = -1;
        foreach (var (tag, type, count, valueAt) in Entries(t, ifd0, little))
        {
            if (tag == 0x0132) fallback = Ascii(t, type, count, valueAt, little);
            else if (tag == 0x8769) exifIfd = (int)U32(t, valueAt, little);
        }
        if (exifIfd > 0)
            foreach (var (tag, type, count, valueAt) in Entries(t, exifIfd, little))
                if (tag == 0x9003 && Ascii(t, type, count, valueAt, little) is { } taken) return taken;
        return fallback;
    }

    private static List<(int Tag, int Type, int Count, int ValueAt)> Entries(ReadOnlySpan<byte> t, int ifd, bool little)
    {
        var list = new List<(int, int, int, int)>();
        if (ifd <= 0 || ifd + 2 > t.Length) return list;
        int n = U16(t, ifd, little);
        for (int i = 0; i < n; i++)
        {
            int e = ifd + 2 + i * 12;
            if (e + 12 > t.Length) break;
            list.Add((U16(t, e, little), U16(t, e + 2, little), (int)U32(t, e + 4, little), e + 8));
        }
        return list;
    }

    private static DateTime? Ascii(ReadOnlySpan<byte> t, int type, int count, int valueAt, bool little)
    {
        if (type != 2 || count < 19 || count > 64) return null;
        int at = count <= 4 ? valueAt : (int)U32(t, valueAt, little);
        if (at < 0 || at + 19 > t.Length) return null;
        var text = Encoding.ASCII.GetString(t.Slice(at, 19));
        return DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt : null;
    }

    private static int U16(ReadOnlySpan<byte> t, int at, bool little)
        => at + 2 > t.Length ? 0 : little ? t[at] | (t[at + 1] << 8) : (t[at] << 8) | t[at + 1];

    private static uint U32(ReadOnlySpan<byte> t, int at, bool little)
    {
        if (at < 0 || at + 4 > t.Length) return 0;
        return little
            ? (uint)(t[at] | (t[at + 1] << 8) | (t[at + 2] << 16) | (t[at + 3] << 24))
            : (uint)((t[at] << 24) | (t[at + 1] << 16) | (t[at + 2] << 8) | t[at + 3]);
    }
}

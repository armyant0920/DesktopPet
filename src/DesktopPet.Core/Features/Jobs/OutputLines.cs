using System.Globalization;
using System.Text;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>
/// 把指令的輸出（一串位元組）切成一行一行，每一行分別判斷編碼：
/// 是合法的 UTF-8 就用 UTF-8，不是的話用 <see cref="Fallback"/>（例如繁體中文 Windows 的 Big5）。
/// <para>
/// 為什麼要一行一行判斷：就算先切成 UTF-8（chcp 65001），還是有程式照舊用系統的字碼頁輸出
/// （例如 cmd 自己的錯誤訊息「不是內部或外部命令」、舊的命令列工具），整段用同一種編碼一定會有一邊變亂碼。
/// </para>
/// 換行：\n、\r\n、單獨的 \r（進度列常用）都算一行結束。
/// </summary>
public sealed class OutputLines
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const int MaxLine = 64 * 1024;

    private readonly Action<string> _onLine;
    private readonly List<byte> _buf = new();
    private bool _afterCr;

    /// <summary>不是 UTF-8 的行用這個編碼解讀。</summary>
    public Encoding Fallback { get; }

    public OutputLines(Action<string> onLine, Encoding? fallback = null)
    {
        _onLine = onLine;
        Fallback = fallback ?? DefaultFallback();
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            if (b == (byte)'\n')
            {
                if (_afterCr) _afterCr = false; // \r\n：\r 的時候已經結束這一行了
                else Emit();
                continue;
            }
            _afterCr = false;
            if (b == (byte)'\r')
            {
                Emit();
                _afterCr = true;
                continue;
            }
            if (_buf.Count < MaxLine) _buf.Add(b);
        }
    }

    /// <summary>輸出結束：最後一行沒有換行的話也送出去。</summary>
    public void Flush()
    {
        if (_buf.Count > 0) Emit();
        _afterCr = false;
    }

    private void Emit()
    {
        var bytes = _buf.ToArray();
        _buf.Clear();
        _onLine(Decode(bytes, Fallback));
    }

    /// <summary>一行的位元組 → 文字：UTF-8（可以有 BOM）優先，不合法就用 fallback。</summary>
    public static string Decode(byte[] bytes, Encoding fallback)
    {
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try { return StrictUtf8.GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { }
        try { return fallback.GetString(bytes); }
        catch { return Encoding.UTF8.GetString(bytes); }
    }

    private static bool _registered;

    /// <summary>
    /// 預設的備用編碼：目前文化的主控台字碼頁（繁體中文是 950）。
    /// App 在 Windows 上會改傳系統實際的主控台字碼頁（GetOEMCP）。
    /// </summary>
    public static Encoding DefaultFallback()
    {
        int cp = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        return CodePage(cp) ?? Encoding.Latin1;
    }

    /// <summary>字碼頁 → 編碼（Big5、Shift-JIS、CP437… 需要先註冊 .NET 內建的 CodePagesEncodingProvider）；不認得 = null。</summary>
    public static Encoding? CodePage(int codePage)
    {
        if (codePage is <= 0 or 65001) return null;
        try
        {
            if (!_registered)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _registered = true;
            }
            return Encoding.GetEncoding(codePage);
        }
        catch { return null; }
    }
}

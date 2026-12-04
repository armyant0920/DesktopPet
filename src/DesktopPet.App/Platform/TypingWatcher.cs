using System.Runtime.InteropServices;
using DesktopPet.Core;
using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 偵測「使用者正在打字」與打字的位置（給寵物讓路用）。
/// <para>
/// 隱私：只看兩件事 —— 系統「最後一次有輸入的時間」有沒有變、而滑鼠沒有動也沒有按（= 在打字），
/// 以及系統的文字插入點（游標閃爍的那條線）在哪裡。不讀按了哪些鍵、不裝鍵盤掛鉤、什麼都不記錄。
/// </para>
/// 用滑鼠滾輪捲動也會被當成打字（看起來一樣），寵物一樣會讓開，沒有壞處。
/// </summary>
internal sealed class TypingWatcher
{
    private uint _lastInput;
    private Vec2 _lastCursor;
    private bool _started;
    private bool _wasDown;
    private Vec2? _lastClick;
    private double _lastLocate = double.NegativeInfinity;
    private (RectD Zone, string Source)? _last;

    /// <summary>上一次找到的打字位置的說明（除錯圖層用）。</summary>
    public string LastInfo { get; private set; } = "還沒有打字";

    /// <summary>每一格呼叫；這一格有打字的話回傳要讓開的範圍。</summary>
    public (RectD Zone, string Source)? Poll(double now, Vec2 cursor, double dpi)
    {
        bool down = GetAsyncKeyState(VK_LBUTTON) < 0 || GetAsyncKeyState(VK_RBUTTON) < 0 || GetAsyncKeyState(VK_MBUTTON) < 0;
        if (down && !_wasDown) _lastClick = cursor; // 只記位置：開始打字前通常會先點一下輸入框
        _wasDown = down;

        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return null;
        bool input = _started && info.dwTime != _lastInput;
        bool moved = Math.Abs(cursor.X - _lastCursor.X) + Math.Abs(cursor.Y - _lastCursor.Y) > 0.5;
        _started = true;
        _lastInput = info.dwTime;
        _lastCursor = cursor;
        if (!input || moved || down) return null;

        // 連續打字時不用每一格都重新找位置
        if (now - _lastLocate < 0.1) return _last;
        _lastLocate = now;
        try { _last = Locate(cursor, dpi); }
        catch (Exception ex)
        {
            _last = null;
            LastInfo = "找不到打字的位置：" + ex.Message;
        }
        return _last;
    }

    private (RectD Zone, string Source)? Locate(Vec2 cursor, double dpi)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        uint tid = GetWindowThreadProcessId(fg, out _);
        if (!TryGetVisibleRect(fg, out var wr)) return null;
        var window = new RectD(wr.Left, wr.Top, wr.Right, wr.Bottom);

        RectD? caret = null, field = null;
        var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (GetGUIThreadInfo(tid, ref gti) && (gti.flags & (GUI_INMENUMODE | GUI_INMOVESIZE)) == 0)
        {
            if (gti.hwndCaret != IntPtr.Zero && gti.rcCaret.Height > 0)
            {
                var c = ToScreen(gti.hwndCaret, gti.rcCaret);
                // 換算錯了（例如 DPI 處理不一樣的程式）就不要用
                if (window.Inflate(24, 24).Contains(c.Left, c.Top)) caret = c;
            }
            if (gti.hwndFocus != IntPtr.Zero && TryGetVisibleRect(gti.hwndFocus, out var fr) && fr.Width > 0 && fr.Height > 0)
                field = new RectD(fr.Left, fr.Top, fr.Right, fr.Bottom);
        }

        // 都不知道的話，猜「最後點擊的位置」（在這個視窗裡的話），再來是滑鼠
        Vec2? point = _lastClick is { } click && window.Contains(click.X, click.Y) ? click
            : window.Contains(cursor.X, cursor.Y) ? cursor : null;

        var at = caret is { } cr ? new Point((int)cr.Left, (int)cr.Top)
            : point is { } p ? new Point((int)p.X, (int)p.Y) : new Point((int)window.CenterX, (int)window.CenterY);
        var sb = Screen.FromPoint(at).Bounds;
        var result = TypingZone.From(caret, field, point, new RectD(sb.Left, sb.Top, sb.Right, sb.Bottom), dpi);
        LastInfo = result is { } r
            ? $"{r.Source}　{ClassNameOf(gti.hwndCaret != IntPtr.Zero ? gti.hwndCaret : fg)}　範圍 {r.Zone}"
            : $"找不到打字的位置（{ClassNameOf(fg)}）";
        return result;
    }

    /// <summary>插入點（視窗內座標）→ 螢幕座標。沒有處理高 DPI 的程式，座標要再乘上縮放倍率。</summary>
    private static RectD ToScreen(IntPtr hwnd, RECT r)
    {
        double f = ScaleOf(hwnd);
        var origin = new POINT(0, 0);
        ClientToScreen(hwnd, ref origin);
        return new RectD(origin.X + r.Left * f, origin.Y + r.Top * f, origin.X + Math.Max(r.Right, r.Left + 1) * f, origin.Y + r.Bottom * f);
    }

    private static double ScaleOf(IntPtr hwnd)
    {
        try
        {
            int awareness = GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd));
            if (awareness is not (DPI_AWARENESS_UNAWARE or DPI_AWARENESS_SYSTEM_AWARE)) return 1;
            var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (GetDpiForMonitor(mon, 0, out uint dpi, out _) != 0 || dpi == 0) return 1;
            double from = awareness == DPI_AWARENESS_SYSTEM_AWARE ? Math.Max(96, GetDpiForSystem()) : 96;
            return dpi / from;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return 1;
        }
    }
}

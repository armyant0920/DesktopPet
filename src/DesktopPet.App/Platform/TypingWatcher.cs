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
/// <list type="bullet">
/// <item>點一下滑鼠（按下、放開）不算打字：滑鼠動過、按過之後 0.3 秒內的輸入都不算。</item>
/// <item>捲動滑鼠滾輪不算打字（<see cref="WheelWatcher"/>；分辨不出來時才會被當成打字）。</item>
/// <item>沒有文字插入點的程式（例如終端機）：只用「在這個視窗裡最後點擊的位置」猜；
///   點在寵物、對話框這些 DesktopPet 自己的視窗上的不算（那不是你要打字的地方）。都沒有就不讓路。</item>
/// </list>
/// </summary>
internal sealed class TypingWatcher : IDisposable
{
    /// <summary>滑鼠動過、按過之後多久內的輸入不算打字（秒）。</summary>
    private const double MouseQuiet = 0.3;
    /// <summary>新的輸入至少要過這麼久才判斷（等滾輪的原始輸入先到）。</summary>
    private const double Settle = 0.05;

    private readonly WheelWatcher _wheel = new();
    private bool _wheelStarted;
    private uint _lastInput;
    private Vec2 _lastCursor;
    private bool _started;
    private bool _wasDown;
    private double _mouseAt = double.NegativeInfinity;
    private double? _pendingSince;
    private Vec2? _lastClick;
    private IntPtr _lastClickRoot;
    private double _lastLocate = double.NegativeInfinity;
    private (RectD Zone, string Source)? _last;

    /// <summary>上一次找到的打字位置的說明（除錯圖層用）。</summary>
    public string LastInfo { get; private set; } = "還沒有打字";

    /// <summary>分得出捲動滾輪和打字。</summary>
    public bool KnowsWheel => _wheel.Running;

    /// <summary>不需要偵測打字時：停掉分辨滾輪的背景執行緒（下次 <see cref="Poll"/> 時再開）。</summary>
    public void Pause()
    {
        if (!_wheelStarted) return;
        _wheelStarted = false;
        _wheel.Dispose();
        _started = false;
        _pendingSince = null;
    }

    public void Dispose() => _wheel.Dispose();

    /// <summary>每一格呼叫；這一格有打字的話回傳要讓開的範圍。</summary>
    public (RectD Zone, string Source)? Poll(double now, Vec2 cursor, double dpi)
    {
        if (!_wheelStarted)
        {
            _wheelStarted = true;
            _wheel.Start();
        }
        bool down = GetAsyncKeyState(VK_LBUTTON) < 0 || GetAsyncKeyState(VK_RBUTTON) < 0 || GetAsyncKeyState(VK_MBUTTON) < 0;
        if (down && !_wasDown) RememberClick(cursor);
        _wasDown = down;
        bool moved = _started && Math.Abs(cursor.X - _lastCursor.X) + Math.Abs(cursor.Y - _lastCursor.Y) > 0.5;
        _lastCursor = cursor;
        if (down || moved) _mouseAt = now;

        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return null;
        bool input = _started && info.dwTime != _lastInput;
        _started = true;
        _lastInput = info.dwTime;
        if (input) _pendingSince ??= now;

        // 等一下再判斷：滾輪的原始輸入在另一個執行緒上，可能比這一格晚一點點到
        if (_pendingSince is not { } since || now - since < Settle) return null;
        _pendingSince = null;
        if (now - _mouseAt < MouseQuiet) return null;      // 點擊、移動滑鼠
        if (_wheel.WasWheel(_lastInput)) return null;        // 捲動

        // 連續打字時不用每一格都重新找位置
        if (now - _lastLocate < 0.1) return _last;
        _lastLocate = now;
        try { _last = Locate(dpi); }
        catch (Exception ex)
        {
            _last = null;
            LastInfo = "找不到打字的位置：" + ex.Message;
        }
        return _last;
    }

    /// <summary>
    /// 記下點擊的位置與那裡的視窗（開始打字前通常會先點一下輸入框）。
    /// 點在 DesktopPet 自己的視窗（寵物、對話框、小卡）上的不算：焦點不會移過來，你也不會在那裡打字。
    /// </summary>
    private void RememberClick(Vec2 cursor)
    {
        int x = (int)Math.Round(cursor.X), y = (int)Math.Round(cursor.Y);
        if (IsOwnWindowAt(x, y)) return;
        var h = WindowFromPoint(new POINT(x, y));
        _lastClick = cursor;
        _lastClickRoot = h != IntPtr.Zero ? GetAncestor(h, GA_ROOT) : IntPtr.Zero;
    }

    private (RectD Zone, string Source)? Locate(double dpi)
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

        // 都不知道的話，猜「最後點擊的位置」：要是點在這個視窗上（點了才切過來的）。
        // 不用滑鼠的位置猜：打字時滑鼠可能停在任何地方（例如剛點過的寵物身上）
        Vec2? point = _lastClick is { } click && _lastClickRoot == fg && window.Contains(click.X, click.Y) ? click : null;

        var at = caret is { } cr ? new Point((int)cr.Left, (int)cr.Top)
            : point is { } p ? new Point((int)p.X, (int)p.Y) : new Point((int)window.CenterX, (int)window.CenterY);
        var sb = Screen.FromPoint(at).Bounds;
        var result = TypingZone.From(caret, field, point, new RectD(sb.Left, sb.Top, sb.Right, sb.Bottom), dpi);
        LastInfo = result is { } r
            ? $"{r.Source}　{ClassNameOf(gti.hwndCaret != IntPtr.Zero ? gti.hwndCaret : fg)}　範圍 {r.Zone}"
            : $"不知道在哪裡打字，不讓路（{ClassNameOf(fg)}：沒有文字游標，也沒有點過這個視窗）";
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

using DesktopPet.Core;
using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>某一刻的桌面狀態。</summary>
internal sealed record DesktopSnapshot(
    IReadOnlyList<DesktopIcon> Icons,
    bool IconsAvailable,
    bool Fullscreen,
    IReadOnlyList<RectD> Windows,
    string? Error);

/// <summary>
/// 背景執行緒：定期讀取桌面圖示、判斷哪些圖示被其他視窗擋住、偵測全螢幕程式。
/// 結果透過 SynchronizationContext 交回 UI 執行緒。
/// </summary>
internal sealed class DesktopScanner : IDisposable
{
    private readonly SynchronizationContext _ui;
    private readonly Action<DesktopSnapshot> _onSnapshot;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _running = true;
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1.2);
    public volatile bool ReadIcons = true;
    public double IconImageScale = 1, IconOffsetX, IconOffsetY;
    /// <summary>主螢幕 DPI 縮放（1 = 100%）。</summary>
    public double DpiScale = 1;

    public DesktopScanner(SynchronizationContext ui, Action<DesktopSnapshot> onSnapshot)
    {
        _ui = ui;
        _onSnapshot = onSnapshot;
        _thread = new Thread(Run) { IsBackground = true, Name = "DesktopScanner", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public void Start() => _thread.Start();

    /// <summary>立刻再掃一次（例如解析度改變後）。</summary>
    public void Poke() => _wake.Set();

    private void Run()
    {
        using var reader = new DesktopIconReader();
        string? lastError = null;
        while (_running)
        {
            try
            {
                reader.ImageScale = IconImageScale;
                reader.OffsetX = IconOffsetX;
                reader.OffsetY = IconOffsetY;
                var icons = ReadIcons ? reader.Read(DpiScale) : new List<DesktopIcon>();
                var windows = VisibleWindows();
                if (icons != null)
                    foreach (var icon in icons)
                    {
                        var c = new Vec2((icon.ImageRect.Left + icon.ImageRect.Right) / 2, (icon.ImageRect.Top + icon.ImageRect.Bottom) / 2);
                        icon.Covered = windows.Any(w => w.Contains(c.X, c.Y));
                    }
                bool fullscreen = IsFullscreenAppActive();
                string? err = icons == null ? reader.LastError ?? "無法讀取桌面圖示" : null;
                if (err != null && err != lastError) Log.Warn("讀取桌面圖示失敗：" + err);
                lastError = err;
                var snap = new DesktopSnapshot(icons ?? new List<DesktopIcon>(), icons != null, fullscreen, windows, err);
                _ui.Post(_ => { if (_running) _onSnapshot(snap); }, null);
            }
            catch (Exception ex)
            {
                Log.Error("DesktopScanner", ex);
            }
            _wake.WaitOne(Interval);
        }
    }

    /// <summary>目前看得見、會擋住桌面的一般視窗。</summary>
    private List<RectD> VisibleWindows()
    {
        var list = new List<RectD>();
        var shell = GetShellWindow();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == shell || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == _ownPid) return true;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            // 疊加層（遊戲/顯卡的覆蓋畫面）通常是滑鼠穿透的分層視窗：不算擋住
            if ((ex & WS_EX_TRANSPARENT) != 0) return true;
            if ((ex & WS_EX_NOACTIVATE) != 0 && (ex & WS_EX_TOOLWINDOW) != 0) return true;
            string cls = ClassNameOf(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if (!TryGetVisibleRect(hwnd, out var r) || r.Width < 8 || r.Height < 8) return true;
            list.Add(new RectD(r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>是否有全螢幕程式（遊戲、簡報、影片）在前景。</summary>
    private bool IsFullscreenAppActive()
    {
        if (SHQueryUserNotificationState(out int state) == 0
            && state is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE)
            return true;

        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow()) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _ownPid) return false;
        string cls = ClassNameOf(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        // 有標題列的視窗只是「最大化」（工作列自動隱藏時也會蓋滿螢幕），不是全螢幕
        if ((GetWindowLong(fg, GWL_STYLE) & WS_CAPTION) == WS_CAPTION) return false;
        if (!GetWindowRect(fg, out var r)) return false;
        var mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(2000);
        _wake.Dispose();
    }
}

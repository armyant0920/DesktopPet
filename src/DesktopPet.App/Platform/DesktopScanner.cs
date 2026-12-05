using DesktopPet.Core;
using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>某一刻的桌面狀態。</summary>
internal sealed record DesktopSnapshot(
    IReadOnlyList<DesktopIcon> Icons,
    bool IconsAvailable,
    bool Fullscreen,
    string? FullscreenReason,
    IReadOnlyList<string> Blockers,
    string? Error,
    IReadOnlyList<WindowSurface> Windows,
    bool WindowsAvailable,
    string? WindowError,
    IReadOnlyList<WindowSurface> WorkWindows);

/// <summary>
/// 背景執行緒：定期讀取桌面圖示、判斷哪些圖示被其他視窗擋住、讀取開著的資料夾視窗、偵測全螢幕程式。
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
    /// <summary>讀取開著的資料夾視窗（寵物可以爬上去、住進去）。</summary>
    public volatile bool ReadWindows = true;
    /// <summary>寵物正在工作的視窗（終端機、VS Code、瀏覽器）：也讀取哪些邊被擋住。</summary>
    public volatile IntPtr[] WorkWindows = Array.Empty<IntPtr>();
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
        using var explorer = new ExplorerWindowReader();
        string? lastError = null, lastWindowError = null;
        while (_running)
        {
            try
            {
                reader.ImageScale = IconImageScale;
                reader.OffsetX = IconOffsetX;
                reader.OffsetY = IconOffsetY;
                var icons = ReadIcons ? reader.Read(DpiScale) : new List<DesktopIcon>();
                var blockers = new Dictionary<IntPtr, int>();
                if (icons != null)
                {
                    var desktopRoot = reader.ViewHwnd != IntPtr.Zero ? GetAncestor(reader.ViewHwnd, GA_ROOT) : IntPtr.Zero;
                    foreach (var icon in icons)
                    {
                        var by = CoveredBy(icon.ImageRect, desktopRoot);
                        icon.Covered = by != IntPtr.Zero;
                        if (icon.Covered) blockers[by] = blockers.GetValueOrDefault(by) + 1;
                    }
                }
                var blockerInfo = blockers.OrderByDescending(kv => kv.Value).Take(4).Select(kv => Describe(kv.Key, kv.Value)).ToList();
                string blockerKey = string.Join("|", blockerInfo);
                if (blockerKey != _lastBlockers)
                {
                    _lastBlockers = blockerKey;
                    if (blockerInfo.Count > 0) Log.Info("擋住桌面圖示的視窗：" + string.Join("；", blockerInfo));
                }
                string? fullscreen = FullscreenReason();
                string? err = icons == null ? reader.LastError ?? "無法讀取桌面圖示" : null;
                if (err != null && err != lastError) Log.Warn("讀取桌面圖示失敗：" + err);
                lastError = err;
                var windows = ReadWindows ? explorer.Read() : new List<WindowSurface>();
                string? winErr = ReadWindows ? explorer.LastError : null;
                if (winErr != null && winErr != lastWindowError) Log.Warn("讀取資料夾視窗失敗：" + winErr);
                lastWindowError = winErr;
                var work = new List<WindowSurface>();
                if (ReadWindows)
                    foreach (var hwnd in WorkWindows)
                        if (!windows.Any(w => w.Handle == hwnd.ToInt64()) && explorer.Surface(hwnd) is { } ws) work.Add(ws);
                var snap = new DesktopSnapshot(icons ?? new List<DesktopIcon>(), icons != null, fullscreen != null, fullscreen, blockerInfo, err,
                    windows, ReadWindows && winErr == null, winErr, work);
                _ui.Post(_ => { if (_running) _onSnapshot(snap); }, null);
            }
            catch (Exception ex)
            {
                Log.Error("DesktopScanner", ex);
            }
            _wake.WaitOne(Interval);
        }
    }

    private string _lastBlockers = "";

    private static readonly (double X, double Y)[] Samples = { (0.5, 0.5), (0.25, 0.25), (0.75, 0.25), (0.25, 0.75), (0.75, 0.75) };

    /// <summary>
    /// 圖示是否被別的視窗擋住：在圖示上取幾個點，問系統「這個點最上面是哪個視窗」。
    /// 系統會自動略過滑鼠穿透、透明像素、隱藏的視窗，比自己列舉視窗矩形準確。
    /// 回傳擋住它的頂層視窗（沒被擋住 = IntPtr.Zero）。
    /// </summary>
    private IntPtr CoveredBy(RectD r, IntPtr desktopRoot)
    {
        int covered = 0, visible = 0;
        IntPtr by = IntPtr.Zero;
        foreach (var (fx, fy) in Samples)
        {
            var pt = new POINT((int)(r.Left + r.Width * fx), (int)(r.Top + r.Height * fy));
            var hit = WindowFromPoint(pt);
            if (hit == IntPtr.Zero) { visible++; continue; }
            var root = GetAncestor(hit, GA_ROOT);
            if (root == IntPtr.Zero) root = hit;
            if (root == desktopRoot || ClassNameOf(root) is "Progman" or "WorkerW") { visible++; continue; }
            GetWindowThreadProcessId(root, out uint pid);
            if (pid == _ownPid) continue; // 自己的寵物剛好站在上面：這個點不算
            if (IsCloaked(root) || IsInvisibleLayered(root)) { visible++; continue; }
            covered++;
            by = root;
        }
        return covered > visible ? by : IntPtr.Zero;
    }

    private static string Describe(IntPtr hwnd, int count)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        string proc = "";
        try { proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
        TryGetVisibleRect(hwnd, out var r);
        string title = TitleOf(hwnd);
        if (title.Length > 24) title = title[..24] + "…";
        return $"{proc}「{title}」[{ClassNameOf(hwnd)}] {r.Left},{r.Top} {r.Width}x{r.Height} 擋 {count} 個";
    }

    /// <summary>
    /// 有全螢幕程式（遊戲、簡報、影片）在前景時，回傳是哪一個（記錄與除錯圖層用）；沒有 = null。
    /// 不採用 SHQueryUserNotificationState 的「忙碌」（QUNS_BUSY）：桌面本身在前景時
    /// （所有視窗都縮到最小、或點了一下桌面）它也會回報忙碌，寵物就會被誤藏起來。
    /// </summary>
    private string? FullscreenReason()
    {
        if (SHQueryUserNotificationState(out int state) == 0)
        {
            if (state == QUNS_RUNNING_D3D_FULL_SCREEN) return "Direct3D 全螢幕程式";
            if (state == QUNS_PRESENTATION_MODE) return "Windows 簡報模式";
        }

        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow()) return null;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _ownPid) return null;
        string cls = ClassNameOf(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return null;
        if (!IsWindowVisible(fg) || IsIconic(fg) || IsCloaked(fg) || IsInvisibleLayered(fg)) return null;
        // 點得穿的透明覆蓋層（錄影、遊戲疊加資訊）不算
        if ((GetWindowLong(fg, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) return null;
        // 有標題列的視窗只是「最大化」（工作列自動隱藏時也會蓋滿螢幕），不是全螢幕
        if ((GetWindowLong(fg, GWL_STYLE) & WS_CAPTION) == WS_CAPTION) return null;
        if (!GetWindowRect(fg, out var r)) return null;
        var mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return null;
        bool covers = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        return covers ? "蓋滿螢幕的視窗：" + Describe(fg) : null;
    }

    private static string Describe(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        string proc = "";
        try { proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
        string title = TitleOf(hwnd);
        if (title.Length > 24) title = title[..24] + "…";
        return $"{proc}「{title}」[{ClassNameOf(hwnd)}]";
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(2000);
        _wake.Dispose();
    }
}

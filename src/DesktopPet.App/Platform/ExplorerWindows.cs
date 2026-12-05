using System.Runtime.InteropServices;
using DesktopPet.Core;
using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;
using static DesktopPet.App.Platform.ShellCom;

namespace DesktopPet.App.Platform;

/// <summary>
/// 讀取開著的檔案總管（資料夾）視窗：位置、正在顯示的資料夾、哪些邊沒被其他視窗擋住。
/// 必須在 STA 執行緒上使用（和 <see cref="DesktopIconReader"/> 同一條掃描執行緒）。
/// </summary>
internal sealed class ExplorerWindowReader : IDisposable
{
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private IShellWindows? _shell;

    public string? LastError { get; private set; }

    /// <summary>
    /// 所有看得到的資料夾視窗（最小化、在別的虛擬桌面上的不算）。
    /// Windows 11 的分頁：每個視窗只取目前顯示的那一頁。
    /// </summary>
    public List<WindowSurface> Read()
    {
        var result = new List<WindowSurface>();
        var best = new Dictionary<IntPtr, (IShellBrowser Browser, int Score)>();
        try
        {
            if (_shell == null)
            {
                var type = Type.GetTypeFromCLSID(CLSID_ShellWindows, throwOnError: true)!;
                _shell = (IShellWindows)Activator.CreateInstance(type)!;
            }
            var shell = _shell;
            int count = shell.Count;
            for (int i = 0; i < count && i < 64; i++)
            {
                object? disp = null;
                IShellBrowser? browser = null;
                try
                {
                    disp = shell.Item(i);
                    browser = BrowserOf(disp);
                    if (browser == null || browser.GetWindow(out var tab) != 0 || tab == IntPtr.Zero) continue;
                    var root = GetAncestor(tab, GA_ROOT);
                    if (root == IntPtr.Zero) root = tab;
                    // 只要檔案總管（不要舊版 IE 之類的）
                    if (ClassNameOf(root) != "CabinetWClass") continue;
                    // 目前顯示的分頁：前後順序最前面的分頁視窗，而且看得到
                    var firstTab = FindWindowEx(root, IntPtr.Zero, "ShellTabWindowClass", null);
                    int score = tab == root || tab == firstTab ? 2 : IsWindowVisible(tab) ? 1 : 0;
                    if (best.TryGetValue(root, out var cur))
                    {
                        if (cur.Score >= score) continue;
                        Release(cur.Browser);
                    }
                    best[root] = (browser, score);
                    browser = null; // 交給 best 管理
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException) { }
                finally
                {
                    Release(browser);
                    Release(disp);
                }
            }

            foreach (var (root, (browser, _)) in best)
            {
                if (!IsWindowVisible(root) || IsIconic(root) || IsCloaked(root)) continue;
                if (!TryGetVisibleRect(root, out var r) || r.Width < 80 || r.Height < 60) continue;
                var (path, name) = FolderOf(browser);
                var w = new WindowSurface(root.ToInt64(), new RectD(r.Left, r.Top, r.Right, r.Bottom))
                {
                    FolderPath = path,
                    Title = !string.IsNullOrWhiteSpace(name) ? name! : TitleOf(root),
                };
                SampleExposure(w, root);
                result.Add(w);
            }
            LastError = null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException or ArgumentException or UnauthorizedAccessException)
        {
            // 檔案總管重新啟動後舊的物件會失效：下次重新建立
            LastError = ex.Message;
            Release(_shell);
            _shell = null;
        }
        finally
        {
            foreach (var b in best.Values) Release(b.Browser);
        }
        return result;
    }

    /// <summary>
    /// 不是資料夾的視窗（寵物在上面工作的終端機、瀏覽器…）：位置與哪些邊沒被擋住。
    /// 看不到、太小 = null。
    /// </summary>
    public WindowSurface? Surface(IntPtr hwnd)
    {
        if (!IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return null;
        if (!TryGetVisibleRect(hwnd, out var r) || r.Width < 80 || r.Height < 60) return null;
        var w = new WindowSurface(hwnd.ToInt64(), new RectD(r.Left, r.Top, r.Right, r.Bottom)) { Title = TitleOf(hwnd) };
        SampleExposure(w, hwnd);
        return w;
    }

    public void Dispose()
    {
        Release(_shell);
        _shell = null;
    }

    private static IShellBrowser? BrowserOf(object? disp)
    {
        if (disp is not IComServiceProvider sp) return null;
        var sid = SID_STopLevelBrowser;
        var iid = typeof(IShellBrowser).GUID;
        try { return sp.QueryService(ref sid, ref iid) as IShellBrowser; }
        catch (COMException) { return null; }
    }

    /// <summary>視窗正在顯示的資料夾：檔案系統路徑（「本機」之類的虛擬資料夾是 null）與顯示名稱。</summary>
    private static (string? Path, string? Name) FolderOf(IShellBrowser browser)
    {
        object? viewObj = null, folderObj = null;
        try
        {
            if (browser.QueryActiveShellView(out viewObj) != 0 || viewObj is not IFolderView view) return (null, null);
            var iid = typeof(IPersistFolder2).GUID;
            if (view.GetFolder(ref iid, out var ppv) != 0 || ppv == IntPtr.Zero) return (null, null);
            try { folderObj = Marshal.GetObjectForIUnknown(ppv); }
            finally { Marshal.Release(ppv); }
            if (folderObj is not IPersistFolder2 pf || pf.GetCurFolder(out var pidl) != 0 || pidl == IntPtr.Zero) return (null, null);
            try
            {
                var path = NameOf(pidl, SIGDN_FILESYSPATH);
                if (path != null && !Directory.Exists(path)) path = null; // 例如 zip 檔裡面
                return (path, NameOf(pidl, SIGDN_NORMALDISPLAY));
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException) { return (null, null); }
        finally
        {
            Release(folderObj);
            Release(viewObj);
        }
    }

    /// <summary>
    /// 沿著頂邊、左右兩側取點，問系統「這個點最上面是哪個視窗」：是這個視窗自己（或我們的寵物）= 露出來。
    /// 和判斷桌面圖示有沒有被擋住的方法一樣，會自動處理所有程式的視窗（不只檔案總管）。
    /// </summary>
    private void SampleExposure(WindowSurface w, IntPtr root)
    {
        var f = w.Frame;
        int top = (int)f.Top + 3, left = (int)f.Left + 3, right = (int)f.Right - 4;
        w.TopExposed = SampleEdge(root, f.Width, t => new POINT((int)(f.Left + t), top));
        w.LeftExposed = SampleEdge(root, f.Height, t => new POINT(left, (int)(f.Top + t)));
        w.RightExposed = SampleEdge(root, f.Height, t => new POINT(right, (int)(f.Top + t)));
    }

    private IReadOnlyList<(double From, double To)> SampleEdge(IntPtr root, double length, Func<double, POINT> at)
    {
        int n = Math.Clamp((int)(length / 16), 4, 120);
        var pos = new double[n + 1];
        var open = new bool[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double t = length * i / n;
            pos[i] = t;
            open[i] = IsOpen(root, at(Math.Clamp(t, 3, length - 4)));
        }
        return WindowGeometry.FromSamples(pos, open, length);
    }

    private bool IsOpen(IntPtr root, POINT pt)
    {
        var hit = WindowFromPoint(pt);
        if (hit == IntPtr.Zero) return true;
        var r = GetAncestor(hit, GA_ROOT);
        if (r == IntPtr.Zero) r = hit;
        if (r == root) return true;
        GetWindowThreadProcessId(r, out uint pid);
        return pid == _ownPid; // 自己的寵物、除錯圖層不算擋住
    }
}

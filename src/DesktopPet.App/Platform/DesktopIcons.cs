using System.Runtime.InteropServices;
using DesktopPet.Core;
using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;
using static DesktopPet.App.Platform.ShellCom;

namespace DesktopPet.App.Platform;

/// <summary>
/// 透過 Shell COM 介面讀取桌面圖示的位置（和 Explorer 問「桌面這個資料夾檢視」）。
/// 必須在 STA 執行緒上使用。Explorer 重新啟動時會自動重新連線。
/// </summary>
internal sealed class DesktopIconReader : IDisposable
{
    private IFolderView? _view;
    private IntPtr _viewHwnd;

    /// <summary>可微調的換算參數（若圖示框線對不準，可在 settings.json 調整）。</summary>
    public double ImageScale { get; set; } = 1;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }

    public string? LastError { get; private set; }

    /// <summary>桌面檢視（SHELLDLL_DefView）的視窗代碼。</summary>
    public IntPtr ViewHwnd => _viewHwnd;

    public List<DesktopIcon>? Read(double dpiScale)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (_view == null) Connect();
                if (_view == null) return null;
                var list = ReadIcons(_view, dpiScale);
                LastError = null;
                return list;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException or ArgumentException)
            {
                // Explorer 重啟後舊的 COM 物件會失效：重新連線一次
                LastError = ex.Message;
                Release();
            }
        }
        return null;
    }

    private void Connect()
    {
        var type = Type.GetTypeFromCLSID(CLSID_ShellWindows, throwOnError: true)!;
        var shellWindows = (IShellWindows)Activator.CreateInstance(type)!;
        try
        {
            object loc = CSIDL_DESKTOP;
            object root = null!;
            var disp = shellWindows.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (disp == null) return;
            try
            {
                var sp = (IComServiceProvider)disp;
                var sid = SID_STopLevelBrowser;
                var iid = typeof(IShellBrowser).GUID;
                var browser = (IShellBrowser)sp.QueryService(ref sid, ref iid);
                try
                {
                    Marshal.ThrowExceptionForHR(browser.QueryActiveShellView(out var shellView));
                    _view = (IFolderView)shellView;
                    ((IShellView)shellView).GetWindow(out _viewHwnd);
                }
                finally { Marshal.ReleaseComObject(browser); }
            }
            finally { Marshal.ReleaseComObject(disp); }
        }
        finally { Marshal.ReleaseComObject(shellWindows); }
    }

    private List<DesktopIcon> ReadIcons(IFolderView view, double dpiScale)
    {
        var result = new List<DesktopIcon>();

        // 使用者把「顯示桌面圖示」關掉時，清單控制項會被隱藏
        var list = FindWindowEx(_viewHwnd, IntPtr.Zero, "SysListView32", null);
        if (_viewHwnd != IntPtr.Zero && !IsWindowVisible(_viewHwnd)) return result;
        if (list != IntPtr.Zero && !IsWindowVisible(list)) return result;

        Marshal.ThrowExceptionForHR(view.ItemCount(SVGIO_ALLVIEW, out int count));
        var spacing = new POINT();
        Marshal.ThrowExceptionForHR(view.GetSpacing(ref spacing));

        int iconSize = 48;
        if (view is IFolderView2 v2 && v2.GetViewModeAndIconSize(out _, out int size) == 0 && size > 0) iconSize = size;
        // 回報的是「邏輯」大小；實際像素多半要乘上 DPI 縮放，但不可能比格子還大
        double img = iconSize * dpiScale;
        if (img > spacing.X * 0.95) img = iconSize;
        img *= ImageScale;

        var origin = new POINT(0, 0);
        if (_viewHwnd != IntPtr.Zero) ClientToScreen(list != IntPtr.Zero ? list : _viewHwnd, ref origin);

        var v2b = view as IFolderView2;
        for (int i = 0; i < count; i++)
        {
            if (view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
            try
            {
                if (view.GetItemPosition(pidl, out var pt) != 0) continue;
                // GetItemPosition 回傳的是「圖示圖片」的左上角（不是整格）；圖片上方約有 2px 邊距。
                // 格子（含文字）以圖片為中心左右展開。
                double pad = Math.Round(2 * dpiScale);
                double ix = Math.Round(origin.X + pt.X + OffsetX), iy = Math.Round(origin.Y + pt.Y + pad + OffsetY);
                double side = Math.Round(img);
                var image = RectD.FromXYWH(ix, iy, side, side);
                var item = RectD.FromXYWH(Math.Round(ix + side / 2 - spacing.X / 2.0), iy - pad, spacing.X, spacing.Y);
                var (name, path) = v2b != null ? NameOf(v2b, i) : ("", null);
                result.Add(new DesktopIcon { Name = name, Path = path, ItemRect = item, ImageRect = image });
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        return result;
    }

    private static (string Name, string? Path) NameOf(IFolderView2 view, int index)
    {
        var iid = typeof(IShellItem).GUID;
        if (view.GetItem(index, ref iid, out var obj) != 0 || obj is not IShellItem item) return ("", null);
        try
        {
            string name = "";
            string? path = null;
            if (item.GetDisplayName(SIGDN_NORMALDISPLAY, out var p1) == 0 && p1 != IntPtr.Zero)
            {
                name = Marshal.PtrToStringUni(p1) ?? "";
                Marshal.FreeCoTaskMem(p1);
            }
            if (item.GetDisplayName(SIGDN_FILESYSPATH, out var p2) == 0 && p2 != IntPtr.Zero)
            {
                path = Marshal.PtrToStringUni(p2);
                Marshal.FreeCoTaskMem(p2);
            }
            return (name, path);
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    private void Release()
    {
        if (_view != null)
        {
            try { Marshal.ReleaseComObject(_view); } catch { }
            _view = null;
        }
        _viewHwnd = IntPtr.Zero;
    }

    public void Dispose() => Release();
}

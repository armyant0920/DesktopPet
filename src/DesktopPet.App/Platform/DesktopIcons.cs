using System.Runtime.InteropServices;
using DesktopPet.Core;
using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;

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

    // ───────── COM 宣告 ─────────

    private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private const int CSIDL_DESKTOP = 0;
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 2;
    private const uint SIGDN_NORMALDISPLAY = 0;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object Item([In, MarshalAs(UnmanagedType.Struct)] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object _NewEnum();
        void Register(IntPtr pid, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, IntPtr pvarloc, IntPtr pvarlocRoot, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, IntPtr pvarLoc);
        void OnActivated(int cookie, short active);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([In, MarshalAs(UnmanagedType.Struct)] ref object pvarLoc,
            [In, MarshalAs(UnmanagedType.Struct)] ref object pvarLocRoot, int swClass, out int pHwnd, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid guidService, ref Guid riid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        // IOleWindow
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(int enterMode);
        // IShellBrowser
        [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [PreserveSig] int SetStatusTextSB(IntPtr text);
        [PreserveSig] int EnableModelessSB(int enable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr msg, short id);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out IntPtr stream);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr hwnd);
        [PreserveSig] int SendControlMsg(uint id, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr ret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object shellView);
        [PreserveSig] int OnViewWindowActive(IntPtr shellView);
        [PreserveSig] int SetToolbarItems(IntPtr buttons, uint count, uint flags);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        // IOleWindow（只會用到這一個）
        [PreserveSig] int GetWindow(out IntPtr hwnd);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int item);
        [PreserveSig] int GetFocusedItem(out int item);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT pt);
        [PreserveSig] int GetSpacing(ref POINT pt);
        [PreserveSig] int GetDefaultSpacing(out POINT pt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int item, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint count, IntPtr pidls, IntPtr points, uint flags);
    }

    [ComImport, Guid("1af3a467-214f-4298-908e-06b03e0b39f9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2 : IFolderView
    {
        // C# 的 COM 介面繼承必須重新宣告父介面的方法（順序 = vtable 順序）
        [PreserveSig] new int GetCurrentViewMode(out uint mode);
        [PreserveSig] new int SetCurrentViewMode(uint mode);
        [PreserveSig] new int GetFolder(ref Guid riid, out IntPtr ppv);
        [PreserveSig] new int Item(int index, out IntPtr pidl);
        [PreserveSig] new int ItemCount(uint flags, out int count);
        [PreserveSig] new int Items(uint flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] new int GetSelectionMarkedItem(out int item);
        [PreserveSig] new int GetFocusedItem(out int item);
        [PreserveSig] new int GetItemPosition(IntPtr pidl, out POINT pt);
        [PreserveSig] new int GetSpacing(ref POINT pt);
        [PreserveSig] new int GetDefaultSpacing(out POINT pt);
        [PreserveSig] new int GetAutoArrange();
        [PreserveSig] new int SelectItem(int item, uint flags);
        [PreserveSig] new int SelectAndPositionItems(uint count, IntPtr pidls, IntPtr points, uint flags);
        // IFolderView2
        [PreserveSig] int SetGroupBy(IntPtr key, int ascending);
        [PreserveSig] int GetGroupBy(IntPtr key, out int ascending);
        [PreserveSig] int SetViewProperty(IntPtr pidl, IntPtr key, IntPtr value);
        [PreserveSig] int GetViewProperty(IntPtr pidl, IntPtr key, IntPtr value);
        [PreserveSig] int SetTileViewProperties(IntPtr pidl, IntPtr propList);
        [PreserveSig] int SetExtendedTileViewProperties(IntPtr pidl, IntPtr propList);
        [PreserveSig] int SetText(int type, IntPtr text);
        [PreserveSig] int SetCurrentFolderFlags(uint mask, uint flags);
        [PreserveSig] int GetCurrentFolderFlags(out uint flags);
        [PreserveSig] int GetSortColumnCount(out int count);
        [PreserveSig] int SetSortColumns(IntPtr columns, int count);
        [PreserveSig] int GetSortColumns(IntPtr columns, int count);
        [PreserveSig] int GetItem(int item, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int GetVisibleItem(int start, int previous, out int item);
        [PreserveSig] int GetSelectedItem(int start, out int item);
        [PreserveSig] int GetSelection(int noneImpliesFolder, out IntPtr array);
        [PreserveSig] int GetSelectionState(IntPtr pidl, out uint flags);
        [PreserveSig] int InvokeVerbOnSelection(IntPtr verb);
        [PreserveSig] int SetViewModeAndIconSize(int mode, int imageSize);
        [PreserveSig] int GetViewModeAndIconSize(out int mode, out int imageSize);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IntPtr ppsi);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attribs);
        [PreserveSig] int Compare(IntPtr psi, uint hint, out int order);
    }
}

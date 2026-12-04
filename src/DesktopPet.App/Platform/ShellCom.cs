using System.Runtime.InteropServices;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>和檔案總管（Shell）溝通用的 COM 介面與常數（桌面圖示、資料夾視窗共用）。</summary>
internal static class ShellCom
{
    public static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    public static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    public const int CSIDL_DESKTOP = 0;
    public const int SWC_DESKTOP = 8;
    public const int SWFO_NEEDDISPATCH = 1;
    public const uint SVGIO_ALLVIEW = 2;
    public const uint SIGDN_NORMALDISPLAY = 0;
    public const uint SIGDN_FILESYSPATH = 0x80058000;
    public const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

    /// <summary>pidl 的名稱（SIGDN_*）；失敗回傳 null。</summary>
    public static string? NameOf(IntPtr pidl, uint sigdn)
    {
        if (SHGetNameFromIDList(pidl, sigdn, out var p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public static void Release(object? com)
    {
        if (com != null && Marshal.IsComObject(com))
        {
            try { Marshal.ReleaseComObject(com); } catch { }
        }
    }
}

[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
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
internal interface IComServiceProvider
{
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object QueryService(ref Guid guidService, ref Guid riid);
}

[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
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
internal interface IShellView
{
    // IOleWindow（只會用到這一個）
    [PreserveSig] int GetWindow(out IntPtr hwnd);
}

[ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFolderView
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
internal interface IFolderView2 : IFolderView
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
internal interface IShellItem
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetParent(out IntPtr ppsi);
    [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
    [PreserveSig] int GetAttributes(uint mask, out uint attribs);
    [PreserveSig] int Compare(IntPtr psi, uint hint, out int order);
}

[ComImport, Guid("1AC3D9F0-175C-11d1-95BE-00609797EA4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFolder2
{
    // IPersist
    [PreserveSig] int GetClassID(out Guid clsid);
    // IPersistFolder
    [PreserveSig] int Initialize(IntPtr pidl);
    // IPersistFolder2
    [PreserveSig] int GetCurFolder(out IntPtr pidl);
}

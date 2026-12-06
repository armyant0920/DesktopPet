using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 視窗前後順序：寵物平常緊貼在桌面上面（所有視窗都在牠前面），住在資料夾裡的寵物緊貼在那個資料夾視窗上面。
/// </summary>
internal static class ZOrder
{
    private const uint Flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;

    /// <summary>
    /// 讓 window 緊貼在 target 的上面：target 被點到前面時寵物跟著上來，其他視窗蓋住 target 時也一起蓋住寵物。
    /// 已經在正確位置時什麼都不做（每一格呼叫也很便宜）。
    /// </summary>
    /// <param name="ours">我們自己的其他寵物視窗：好幾隻住在同一個資料夾時可以疊在一起。</param>
    public static void KeepAbove(IntPtr window, IntPtr target, IReadOnlySet<IntPtr> ours)
    {
        // 家被設成「永遠在最上層」（例如 PowerToys）：寵物也置頂，不然會被家蓋住
        if ((GetWindowLong(target, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0)
        {
            if ((GetWindowLong(window, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0)
                SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, Flags);
            return;
        }
        if (IsJustAbove(window, target, ours)) return;
        if ((GetWindowLong(window, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0)
            SetWindowPos(window, HWND_NOTOPMOST, 0, 0, 0, 0, Flags);
        // SetWindowPos 會把視窗放在 insertAfter 的「下面」，所以要找 target 上面的那一個。
        // target 上面是置頂視窗（或什麼都沒有）= target 是一般視窗裡最前面的：放到一般視窗的最前面就對了。
        var prev = GetWindow(target, GW_HWNDPREV);
        bool top = prev == IntPtr.Zero || prev == window || (GetWindowLong(prev, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        SetWindowPos(window, top ? HWND_TOP : prev, 0, 0, 0, 0, Flags);
    }

    /// <summary>window 是否已經在 target 正上方（中間只隔著我們自己的其他寵物）。</summary>
    public static bool IsJustAbove(IntPtr window, IntPtr target, IReadOnlySet<IntPtr> ours)
    {
        var h = GetWindow(target, GW_HWNDPREV);
        for (int guard = 0; h != IntPtr.Zero && guard < 64; guard++)
        {
            if (h == window) return true;
            if (!ours.Contains(h)) return false;
            h = GetWindow(h, GW_HWNDPREV);
        }
        return false;
    }

    /// <summary>
    /// 桌面：放桌面圖示（SHELLDLL_DefView）的頂層視窗。通常是 Progman；換過桌布、按過 Win+Tab 之後
    /// 有些 Windows 版本會搬到某個 WorkerW 裡。找不到 = IntPtr.Zero。
    /// </summary>
    public static IntPtr DesktopHost()
    {
        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return progman;
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (ClassNameOf(h) == "WorkerW" && FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found != IntPtr.Zero ? found : progman;
    }

    /// <summary>
    /// 某個點最上面是哪個頂層視窗，略過自己程式的視窗（例如正被拖著的寵物）、滑鼠穿透的覆蓋層、隱藏或在別的虛擬桌面上的視窗。
    /// </summary>
    public static IntPtr TopWindowAt(int x, int y, uint ownPid)
    {
        int guard = 0;
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && guard < 2000; h = GetWindow(h, GW_HWNDNEXT), guard++)
        {
            if (!IsWindowVisible(h) || IsIconic(h)) continue;
            if (!TryGetVisibleRect(h, out var r) || x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) continue;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == ownPid) continue;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            if ((ex & WS_EX_TRANSPARENT) != 0 && (ex & WS_EX_LAYERED) != 0) continue;
            if (IsCloaked(h) || IsInvisibleLayered(h)) continue;
            return h;
        }
        return IntPtr.Zero;
    }
}

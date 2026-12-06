using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DesktopPet.App.Platform;

/// <summary>
/// 跟 Windows 說「先不要睡」（PowerCreateRequest；用系統管理員執行 powercfg /requests 看得到 DesktopPet 和原因）。
/// 只擋「閒置一段時間自動睡著」：按電源鍵、蓋上筆電、開始功能表的「睡眠」、別的程式直接下的睡眠指令都擋不住。
/// DesktopPet 結束（或當掉）時 Windows 會自動收回，不會留下「永遠不睡」。
/// </summary>
internal sealed class PowerRequest : IDisposable
{
    private IntPtr _handle;
    private bool _system, _display;
    private string? _reason;
    /// <summary>PowerCreateRequest 不能用時改用 SetThreadExecutionState（只在同一條執行緒上呼叫：UI 執行緒）。</summary>
    private bool _threadState;

    public bool Active => _system;

    public void Set(bool system, bool display, string reason)
    {
        display &= system;
        if (system == _system && display == _display && (!system || reason == _reason)) return;
        Clear();
        if (!system) return;

        var h = Create(reason);
        if (h != IntPtr.Zero)
        {
            bool ok = PowerSetRequest(h, PowerRequestSystemRequired);
            if (ok && display) ok = PowerSetRequest(h, PowerRequestDisplayRequired);
            if (ok)
            {
                _handle = h;
                (_system, _display, _reason) = (true, display, reason);
                return;
            }
            Log.Info($"保持醒著：PowerSetRequest 失敗（{Marshal.GetLastWin32Error()}），改用 SetThreadExecutionState");
            PowerClearRequest(h, PowerRequestSystemRequired);
            PowerClearRequest(h, PowerRequestDisplayRequired);
            CloseHandle(h);
        }
        uint flags = ES_CONTINUOUS | ES_SYSTEM_REQUIRED | (display ? ES_DISPLAY_REQUIRED : 0);
        if (SetThreadExecutionState(flags) == 0)
        {
            Log.Info("保持醒著：SetThreadExecutionState 也失敗了");
            return;
        }
        _threadState = true;
        (_system, _display, _reason) = (true, display, reason);
    }

    public void Clear()
    {
        if (_handle != IntPtr.Zero)
        {
            if (_display) PowerClearRequest(_handle, PowerRequestDisplayRequired);
            PowerClearRequest(_handle, PowerRequestSystemRequired);
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
        if (_threadState)
        {
            SetThreadExecutionState(ES_CONTINUOUS);
            _threadState = false;
        }
        (_system, _display, _reason) = (false, false, null);
    }

    public void Dispose() => Clear();

    private static IntPtr Create(string reason)
    {
        var text = Marshal.StringToHGlobalUni(reason);
        try
        {
            var ctx = new REASON_CONTEXT { Version = POWER_REQUEST_CONTEXT_VERSION, Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING, SimpleReasonString = text };
            var h = PowerCreateRequest(ref ctx);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                Log.Info($"保持醒著：PowerCreateRequest 失敗（{Marshal.GetLastWin32Error()}），改用 SetThreadExecutionState");
                return IntPtr.Zero;
            }
            return h;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    // ───────── 政策：程式要求「不要睡」會不會被忽略 ─────────

    /// <summary>電源設定「允許系統必要要求」（群組原則：允許應用程式防止自動睡眠）。</summary>
    private static readonly Guid AllowSystemRequired = new("A4B195F5-8225-47D8-8012-9D41369786E2");
    private static readonly Guid SubSleep = new("238C9FA8-0AAD-41ED-83F4-97BE242C8F20");

    /// <summary>
    /// 這台電腦會不會忽略程式的「先不要睡」：公司的群組原則或電源計畫關掉了「允許應用程式防止自動睡眠」時回傳說明；
    /// 不會（或看不出來）時是 null。只讀設定，不用系統管理員權限。
    /// </summary>
    public static string? IgnoredBecause(bool onBattery)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Power\PowerSettings\" + AllowSystemRequired.ToString("D").ToUpperInvariant());
            if (key?.GetValue(onBattery ? "DCSettingIndex" : "ACSettingIndex") is int policy)
                return policy == 0 ? "公司的電腦政策（群組原則）關掉了「允許應用程式防止自動睡眠」，Windows 會忽略 DesktopPet 的要求" : null;
        }
        catch { }
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var scheme) != 0 || scheme == IntPtr.Zero) return null;
            try
            {
                var s = Marshal.PtrToStructure<Guid>(scheme);
                var sub = SubSleep;
                var setting = AllowSystemRequired;
                uint err = onBattery
                    ? PowerReadDCValueIndex(IntPtr.Zero, ref s, ref sub, ref setting, out var value)
                    : PowerReadACValueIndex(IntPtr.Zero, ref s, ref sub, ref setting, out value);
                if (err == 0 && value == 0)
                    return "這台電腦的電源計畫設定成「不允許系統必要要求」，Windows 會忽略 DesktopPet 的要求";
            }
            finally
            {
                LocalFree(scheme);
            }
        }
        catch { }
        return null;
    }

    // ───────── Win32 ─────────

    private const int PowerRequestDisplayRequired = 0, PowerRequestSystemRequired = 1;
    private const uint POWER_REQUEST_CONTEXT_VERSION = 0, POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

    /// <summary>REASON_CONTEXT：後面補齊 union 的大小（Detailed 的版本比較大）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct REASON_CONTEXT
    {
        public uint Version;
        public uint Flags;
        public IntPtr SimpleReasonString;
        public IntPtr Pad1, Pad2, Pad3;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(IntPtr handle, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(IntPtr handle, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint dcValueIndex);
}

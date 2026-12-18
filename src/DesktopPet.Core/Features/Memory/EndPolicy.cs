namespace DesktopPet.Core.Features.Memory;

/// <summary>
/// 哪些行程可以從記憶體頁面結束。只有「你自己開的、不是 Windows 本身」的程式可以：
/// 和 DesktopPet 同一個使用者與登入階段、不在保護清單、不是 Windows 標成關鍵的行程、不是 DesktopPet 自己。
/// 別的 DesktopPet（殘留的舊版）可以結束。
/// </summary>
public static class EndPolicy
{
    /// <summary>
    /// 桌面本身要用的程式（就算是你的使用者在跑也不能結束：工作列、輸入法、視窗畫面會壞掉）。行程名稱，不分大小寫。
    /// </summary>
    public static readonly IReadOnlySet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "System Idle Process", "Registry", "Memory Compression", "Secure System",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost",
        "explorer", "sihost", "ctfmon", "taskhostw", "RuntimeBroker", "dllhost", "conhost", "audiodg", "spoolsv",
        "StartMenuExperienceHost", "ShellExperienceHost", "SearchHost", "SearchApp", "SearchIndexer", "TextInputHost",
        "ApplicationFrameHost", "SystemSettings", "LockApp", "LogonUI", "userinit", "WUDFHost", "dasHost",
        "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "SgrmBroker", "smartscreen",
        "WmiPrvSE", "MoUsoCoreWorker", "TiWorker", "TrustedInstaller", "wlanext", "unsecapp", "Widgets", "WidgetService",
        "ShellHost", "PhoneExperienceHost", "CrossDeviceResume",
    };

    /// <summary>這個行程可不可以結束：可以 = null，不行 = 給你看的原因。</summary>
    public static string? WhyNot(ProcessSample p, int selfPid)
    {
        if (p.Pid == selfPid) return "這是 DesktopPet 自己";
        if (p.Pid is 0 or 4 || Protected.Contains(p.Name)) return "Windows 本身要用的程式";
        if (p.Critical) return "Windows 的關鍵程式";
        if (!p.Mine) return "系統或其他使用者的程式";
        return null;
    }

    public static bool CanEnd(ProcessSample p, int selfPid) => WhyNot(p, selfPid) == null;
}

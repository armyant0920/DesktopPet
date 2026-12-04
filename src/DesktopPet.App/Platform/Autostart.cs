using Microsoft.Win32;

namespace DesktopPet.App.Platform;

/// <summary>開機自動啟動（寫入目前使用者的 Run 機碼，不需要系統管理員權限）。</summary>
internal static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "DesktopPet";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return k?.GetValue(Name) is string s && s.Contains(Environment.ProcessPath ?? "\u0000", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled && Environment.ProcessPath is { } exe) k.SetValue(Name, $"\"{exe}\"");
        else k.DeleteValue(Name, false);
    }
}

using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Features.Files;

namespace DesktopPet.App;

/// <summary>
/// 整理檔案（<see cref="FileToolsWindow"/>）：全部重新命名、找出內容重複的檔案。
/// 入口：系統匣選單、寵物選單（住在資料夾裡的寵物直接整理牠的家）、把資料夾拖給寵物。
/// 改名、移動只在使用者按了按鈕、確認之後做；不刪除、寫紀錄可以復原；系統資料夾、整個磁碟不能改（<see cref="UnsafeFolder"/>）。
/// </summary>
internal sealed partial class PetApp
{
    private FileToolsWindow? _fileTools;
    /// <summary>打開整理檔案的那隻寵物（忙、完成時反應）。</summary>
    private PetHost? _fileToolsPet;

    private void ShowFileTools(string? folder = null, FileToolsWindow.Page page = FileToolsWindow.Page.Rename, PetHost? host = null)
    {
        HidePanel();
        _fileToolsPet = host ?? _pets.FirstOrDefault(h => !h.Away && !h.Temporary);
        if (_fileTools is { IsDisposed: false } w)
        {
            if (w.WindowState == FormWindowState.Minimized) w.WindowState = FormWindowState.Normal;
            w.Open(folder, page);
            w.Activate();
            return;
        }
        w = new FileToolsWindow(AppPaths.FileLogs, UnsafeFolder);
        w.Busy += () => PetOf(_fileToolsPet)?.Pet.React("search", "exclaim", "idle_look");
        w.Finished += ok => { if (ok) PetOf(_fileToolsPet)?.Pet.React("found", "sparkle", "happy"); };
        w.FormClosed += (_, _) => { if (_fileTools == w) _fileTools = null; };
        _fileTools = w;
        w.Open(folder, page);
        w.Show();
        Native.SetForegroundWindow(w.Handle);
    }

    /// <summary>寵物還在（沒被拿掉、沒有藏起來）才反應。</summary>
    private PetHost? PetOf(PetHost? host) => host != null && _pets.Contains(host) && !host.Away ? host : null;

    /// <summary>不能在裡面改名、移動檔案的資料夾：整個磁碟、Windows、Program Files、AppData…；使用者資料夾本身。</summary>
    private static string? UnsafeFolder(string folder)
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var system = new[]
        {
            F(Environment.SpecialFolder.Windows),
            F(Environment.SpecialFolder.ProgramFiles),
            F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.CommonApplicationData),
            F(Environment.SpecialFolder.ApplicationData),
            F(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(F(Environment.SpecialFolder.UserProfile), "AppData"),
            AppContext.BaseDirectory,
        };
        return FolderScan.Unsafe(folder, system, new[] { F(Environment.SpecialFolder.UserProfile) });
    }
}

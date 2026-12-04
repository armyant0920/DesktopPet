using System.Runtime.InteropServices;

namespace DesktopPet.App.Platform;

/// <summary>使用者的常用資料夾（會跟著 OneDrive 等重新導向）。</summary>
internal static class KnownFolders
{
    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static string? DownloadsFolder
    {
        get
        {
            try
            {
                if (SHGetKnownFolderPath(Downloads, 0, IntPtr.Zero, out var p) == 0)
                {
                    var s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    return s;
                }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    /// <summary>搜尋預設會掃描的資料夾。</summary>
    public static IEnumerable<string> SearchRoots()
    {
        yield return Desktop;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (DownloadsFolder is { } d) yield return d;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } od) yield return od;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}

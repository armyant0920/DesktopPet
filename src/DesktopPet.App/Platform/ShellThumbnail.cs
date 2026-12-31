using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DesktopPet.App.Platform;

/// <summary>
/// Windows 檔案總管用的縮圖（影片、PDF、Office…；沒有縮圖時是大圖示）。
/// 在自己的 STA 執行緒上取（有些縮圖要等一下），不卡畫面。
/// </summary>
internal static class ShellThumbnail
{
    public static Task<Bitmap?> GetAsync(string path, int size)
    {
        var done = new TaskCompletionSource<Bitmap?>();
        var t = new Thread(() =>
        {
            try { done.SetResult(Get(path, size)); }
            catch (Exception ex)
            {
                Log.Warn($"取縮圖失敗（{Path.GetFileName(path)}）：{ex.Message}");
                done.SetResult(null);
            }
        })
        { IsBackground = true, Name = "DesktopPet.Thumbnail" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    private static Bitmap? Get(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
        try
        {
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK, out var hbm) != 0 || hbm == IntPtr.Zero)
                return null;
            try { return WithAlpha(hbm); }
            finally { Native.DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    /// <summary>HBITMAP → Bitmap：有透明度的（圖示）保留透明度，沒有的（照片縮圖）照原樣。</summary>
    private static Bitmap WithAlpha(IntPtr hbm)
    {
        using var raw = Image.FromHbitmap(hbm);
        if (Image.GetPixelFormatSize(raw.PixelFormat) != 32) return new Bitmap(raw);
        var rect = new Rectangle(0, 0, raw.Width, raw.Height);
        var data = raw.LockBits(rect, ImageLockMode.ReadOnly, raw.PixelFormat);
        try
        {
            bool hasAlpha = false;
            var row = new byte[data.Stride];
            for (int y = 0; y < data.Height && !hasAlpha; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                for (int x = 3; x < data.Width * 4; x += 4)
                    if (row[x] != 0) { hasAlpha = true; break; }
            }
            if (!hasAlpha) return new Bitmap(raw);
            using var argb = new Bitmap(data.Width, data.Height, data.Stride, PixelFormat.Format32bppArgb, data.Scan0);
            return new Bitmap(argb);
        }
        finally { raw.UnlockBits(data); }
    }

    private const int SIIGBF_BIGGERSIZEOK = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);
}

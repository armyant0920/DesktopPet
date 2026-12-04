using System.Runtime.InteropServices;

namespace DesktopPet.App.Platform;

/// <summary>取得檔案類型的系統小圖示（依副檔名快取，不讀取實際檔案）。</summary>
internal sealed class ShellIcons : IDisposable
{
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
    public ImageList List { get; }

    public ShellIcons(int size)
    {
        List = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(size, size) };
    }

    public int IndexOf(string path, bool isDirectory)
    {
        string key = isDirectory ? "<dir>" : Path.GetExtension(path);
        if (key.Length == 0) key = "<none>";
        if (_index.TryGetValue(key, out int i)) return i;
        i = -1;
        try
        {
            var info = new SHFILEINFO();
            uint attr = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            string probe = isDirectory ? "folder" : "file" + key;
            if (SHGetFileInfo(probe, attr, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES) != IntPtr.Zero
                && info.hIcon != IntPtr.Zero)
            {
                using (var icon = Icon.FromHandle(info.hIcon))
                    List.Images.Add(icon.ToBitmap());
                DestroyIcon(info.hIcon);
                i = List.Images.Count - 1;
            }
        }
        catch (Exception ex) { Log.Warn("SHGetFileInfo 失敗：" + ex.Message); }
        _index[key] = i;
        return i;
    }

    public void Dispose() => List.Dispose();

    private const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);
}

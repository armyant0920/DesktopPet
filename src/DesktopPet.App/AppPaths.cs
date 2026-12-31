namespace DesktopPet.App;

/// <summary>程式使用的資料夾。</summary>
internal static class AppPaths
{
    /// <summary>設定與使用者自訂寵物（漫遊設定檔）：%APPDATA%\DesktopPet</summary>
    public static string RoamingData { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopPet");

    /// <summary>記錄檔：%LOCALAPPDATA%\DesktopPet</summary>
    public static string LocalData { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopPet");

    public static string SettingsFile => Path.Combine(RoamingData, "settings.json");

    /// <summary>使用者自己的寵物（同 id 會覆蓋內建的）。</summary>
    public static string UserPets => Path.Combine(RoamingData, "pets");

    /// <summary>系統匣控制面板的網頁（HTML、CSS、JS；建置時從 src/DesktopPet.App/Panel 複製過來）。</summary>
    public static string Panel => Path.Combine(AppContext.BaseDirectory, "panel");

    /// <summary>控制面板用的 WebView2 資料（快取等；放在使用者自己的資料夾，程式裝在 Program Files 也能寫）。</summary>
    public static string WebViewData => Path.Combine(LocalData, "WebView2");

    /// <summary>整理檔案（重新命名、移走重複的檔案）的紀錄，可以拿來復原。</summary>
    public static string FileLogs => Path.Combine(LocalData, "file-logs");

    /// <summary>claude.ai 的瀏覽器擴充功能（開發時用 repo 裡的 extensions/claude-web）。</summary>
    public static string BrowserExtension
    {
        get
        {
            var pets = BuiltInPets;
            var repo = Path.Combine(Path.GetDirectoryName(pets.TrimEnd('\\', '/')) ?? "", "extensions", "claude-web");
            return Directory.Exists(repo) ? repo : Path.Combine(AppContext.BaseDirectory, "extensions", "claude-web");
        }
    }

    /// <summary>
    /// 內建寵物資料夾。開發時（從 repo 的 bin 執行）直接用 repo 裡的 pets/，
    /// 這樣編輯 JSON 存檔後桌面上的寵物會立刻更新。
    /// </summary>
    public static string BuiltInPets
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var pets = Path.Combine(dir.FullName, "pets");
                if (File.Exists(Path.Combine(pets, "_slime", "pet.json")) && Directory.Exists(Path.Combine(dir.FullName, "src")))
                    return pets;
            }
            return Path.Combine(AppContext.BaseDirectory, "pets");
        }
    }
}

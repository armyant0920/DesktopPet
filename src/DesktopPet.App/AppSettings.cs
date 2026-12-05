using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopPet.App;

/// <summary>使用者設定（%APPDATA%\DesktopPet\settings.json）。可以手動編輯，程式結束時會寫回。</summary>
internal sealed class AppSettings
{
    /// <summary>桌面上的寵物。</summary>
    public List<PetEntry> Pets { get; set; } = new();

    /// <summary>大小等級：-1 小、0 中、1 大、2 特大。</summary>
    public int Size { get; set; }

    /// <summary>每秒最多幾格（30～144）。</summary>
    public int MaxFps { get; set; } = 60;

    public bool IconsArePlatforms { get; set; } = true;
    /// <summary>和開著的資料夾視窗互動：爬上去、站在上面、住進資料夾。</summary>
    public bool WindowsArePlatforms { get; set; } = true;
    public bool HideWhenFullscreen { get; set; } = true;
    public bool Hidden { get; set; }
    public bool FocusMode { get; set; }
    /// <summary>專注模式下寵物的不透明度。</summary>
    public double FocusOpacity { get; set; } = 0.45;
    /// <summary>打字時讓路：擋到正在打字的地方的寵物變淡、讓滑鼠穿透，然後走開。</summary>
    public bool MakeWayWhileTyping { get; set; } = true;
    /// <summary>讓路時的不透明度（0.05～1）。</summary>
    public double TypingOpacity { get; set; } = 0.3;
    /// <summary>停止打字幾秒後，寵物才可以回來（1～30）。</summary>
    public double TypingLinger { get; set; } = 4;
    public bool DebugOverlay { get; set; }

    public HotkeySettings Hotkeys { get; set; } = new();

    /// <summary>寵物的實用功能（搜尋、整理）。</summary>
    public FeatureSettings Features { get; set; } = new();

    /// <summary>寵物替你做的工作（看著 Claude、跑指令、計時）。</summary>
    public JobSettings Jobs { get; set; } = new();

    /// <summary>額外的寵物資料夾（例如和 AI 協作的工作資料夾）。</summary>
    public List<string> ExtraPetFolders { get; set; } = new();

    /// <summary>桌面圖示框線的微調（只有對不準時才需要改）。</summary>
    public IconCalibrationSettings IconCalibration { get; set; } = new();

    public sealed class PetEntry
    {
        public string Id { get; set; } = "";
        /// <summary>個別大小（null = 跟隨全域）。</summary>
        public int? Size { get; set; }
        /// <summary>住在哪個資料夾（完整路徑；null = 桌面寵物）。只有打開這個資料夾時才會出現。</summary>
        public string? Home { get; set; }
        /// <summary>活動範圍：腳底的 x 要在這之間（螢幕像素）；任一個是 null = 不限。</summary>
        public double? AreaLeft { get; set; }
        public double? AreaRight { get; set; }
        /// <summary>自動接 AI 的工作（Claude Code、claude.ai、其他程式的回報）；null = 是。</summary>
        public bool? AcceptsAgents { get; set; }
        /// <summary>這隻寵物負責的指令（null = 沒有）。</summary>
        public CommandJob? Command { get; set; }
    }

    /// <summary>寵物替你執行的指令。</summary>
    public sealed class CommandJob
    {
        public string Command { get; set; } = "";
        /// <summary>在哪個資料夾執行（空的 = 使用者資料夾）。</summary>
        public string? Folder { get; set; }
        /// <summary>每幾分鐘跑一次（0 = 只在你叫牠的時候跑）。有風險的指令不能自動重複。</summary>
        public int RepeatMinutes { get; set; }
        /// <summary>最多跑幾分鐘（超過就停止；0 = 不限，給一直盯著的腳本）。有視窗的程式不會被關掉。</summary>
        public int TimeoutMinutes { get; set; } = 30;
        /// <summary>DesktopPet 開啟時自動開始（給一直盯著的腳本）。有風險的指令不能自動開始。</summary>
        public bool AutoStart { get; set; }
        /// <summary>什麼時候叫你：always 每次跑完、failed 失敗時、changed 輸出和上次不一樣時。</summary>
        public string Notify { get; set; } = "always";
    }

    public sealed class JobSettings
    {
        /// <summary>開啟本機回報（Claude Code、瀏覽器擴充功能、其他程式）。</summary>
        public bool Enabled { get; set; } = true;
        /// <summary>本機回報用的連接埠（只在 127.0.0.1 上聽）。</summary>
        public int Port { get; set; } = Core.Features.Jobs.SignalServer.DefaultPort;
        /// <summary>沒有空的寵物時叫臨時小幫手來接 AI 的工作。</summary>
        public bool Helpers { get; set; } = true;
        /// <summary>同時最多幾隻小幫手（0～6）。</summary>
        public int MaxHelpers { get; set; } = 2;
        /// <summary>工作進行中也在寵物頭上顯示一句話（關掉 = 只有需要你、完成、失敗時才顯示）。</summary>
        public bool ShowWorkingText { get; set; } = true;
        /// <summary>工作中的寵物站到工作所在的視窗上（終端機、VS Code、瀏覽器）；需要開著「和資料夾視窗互動」。</summary>
        public bool StandOnWindows { get; set; } = true;
    }

    public sealed class HotkeySettings
    {
        public string ToggleVisible { get; set; } = "Ctrl+Alt+H";
        public string FocusMode { get; set; } = "Ctrl+Alt+F";
        public string Summon { get; set; } = "Ctrl+Alt+J";
        public string Search { get; set; } = "Ctrl+Alt+S";
    }

    public sealed class FeatureSettings
    {
        /// <summary>整理後放檔案的資料夾：相對路徑 = 在桌面上；也可以寫完整路徑。</summary>
        public string OrganizeFolder { get; set; } = "桌面收納";
        /// <summary>把檔案拖到寵物身上時，讓牠收進整理資料夾。</summary>
        public bool DropToOrganize { get; set; } = true;
        /// <summary>整理桌面時也移動資料夾／捷徑（預設不動，記住上次的選擇）。</summary>
        public bool IncludeFolders { get; set; }
        public bool IncludeShortcuts { get; set; }
        /// <summary>搜尋時額外掃描的資料夾（預設已包含桌面、文件、下載、圖片、影片、音樂、OneDrive）。</summary>
        public List<string> SearchFolders { get; set; } = new();
    }

    public sealed class IconCalibrationSettings
    {
        public double ImageScale { get; set; } = 1;
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [JsonIgnore] public bool IsFirstRun { get; private set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Json) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error("settings.json 讀取失敗，改用預設值", ex);
            try { File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".bad", true); } catch { }
        }
        return new AppSettings { IsFirstRun = true };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.RoamingData);
            var tmp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, AppPaths.SettingsFile, true);
        }
        catch (Exception ex)
        {
            Log.Error("settings.json 寫入失敗", ex);
        }
    }

    public static readonly (int Level, string Label)[] SizeLevels = { (-1, "小"), (0, "中"), (1, "大"), (2, "特大") };
}

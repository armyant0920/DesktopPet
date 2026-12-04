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
    public bool HideWhenFullscreen { get; set; } = true;
    public bool Hidden { get; set; }
    public bool FocusMode { get; set; }
    /// <summary>專注模式下寵物的不透明度。</summary>
    public double FocusOpacity { get; set; } = 0.45;
    public bool DebugOverlay { get; set; }

    public HotkeySettings Hotkeys { get; set; } = new();

    /// <summary>額外的寵物資料夾（例如和 AI 協作的工作資料夾）。</summary>
    public List<string> ExtraPetFolders { get; set; } = new();

    /// <summary>桌面圖示框線的微調（只有對不準時才需要改）。</summary>
    public IconCalibrationSettings IconCalibration { get; set; } = new();

    public sealed class PetEntry
    {
        public string Id { get; set; } = "";
        /// <summary>個別大小（null = 跟隨全域）。</summary>
        public int? Size { get; set; }
    }

    public sealed class HotkeySettings
    {
        public string ToggleVisible { get; set; } = "Ctrl+Alt+H";
        public string FocusMode { get; set; } = "Ctrl+Alt+F";
        public string Summon { get; set; } = "Ctrl+Alt+J";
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

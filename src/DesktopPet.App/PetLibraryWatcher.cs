namespace DesktopPet.App;

/// <summary>
/// 監看寵物資料夾：任何 pet.json 存檔後（延遲一下合併連續事件）重新載入。
/// 這讓「改 JSON → 桌面上的寵物馬上變」成為可能（人或 AI 編輯都適用）。
/// </summary>
internal sealed class PetLibraryWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly System.Windows.Forms.Timer _debounce;

    public PetLibraryWatcher(IEnumerable<string> folders, SynchronizationContext ui, Action reload)
    {
        _debounce = new System.Windows.Forms.Timer { Interval = 400 };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            try { reload(); }
            catch (Exception ex) { Log.Error("熱重載失敗", ex); }
        };

        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                var w = new FileSystemWatcher(folder, "*.json")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
                };
                FileSystemEventHandler h = (_, _) => ui.Post(_ => { _debounce.Stop(); _debounce.Start(); }, null);
                w.Changed += h;
                w.Created += h;
                w.Deleted += h;
                w.Renamed += (_, _) => ui.Post(_ => { _debounce.Stop(); _debounce.Start(); }, null);
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex)
            {
                Log.Warn($"無法監看資料夾 {folder}：{ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _debounce.Dispose();
    }
}

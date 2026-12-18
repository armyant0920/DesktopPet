using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App;

/// <summary>
/// 程式主體：管理寵物、世界（螢幕、工作列、桌面圖示）、影格迴圈、系統匣、快捷鍵、熱重載。
/// 所有東西都在 UI 執行緒上跑；背景執行緒只負責「節拍」與「掃描桌面」。
/// </summary>
internal sealed partial class PetApp : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly SynchronizationContext _ui;
    private readonly MessageWindow _msg;
    private readonly FramePacer _pacer;
    private readonly Hotkeys _hotkeys;
    private readonly DesktopScanner _scanner;
    private readonly PetLibraryWatcher _watcher;
    private readonly World _world;
    private readonly List<PetHost> _pets = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _seed = new();

    private PetLibrary _library = null!;
    private DebugOverlay? _overlay;
    private double _lastFrame;
    private double _lastTopmost;
    private double _lastOverlay;
    private bool _fullscreen;
    private bool _shown;
    private int _frames;
    private double _fpsTime;
    private double _fps;
    private DesktopSnapshot? _lastSnapshot;
    private bool _disposed;
    private string? _lastFrameError;
    private int _frameErrorCount;

    // 效能統計（每秒結算一次，顯示在除錯圖層、偏低時寫進記錄檔）
    private double _perfFrameSum, _perfFrameMax, _perfPresentSum, _perfLatSum, _perfLatMax, _perfOverlaySum;
    private int _perfFrames, _perfOverlayCount, _perfPostedAt;
    private double _perfLastLog = -999;
    private bool _perfAllAsleep;
    private string _perfText = "";

    public PetApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _settings = AppSettings.Load();
        Log.Info($"啟動 v{Application.ProductVersion}，.NET {Environment.Version}，設定檔：{AppPaths.SettingsFile}");

        _world = new World(ReadScreens()) { IconsArePlatforms = _settings.IconsArePlatforms, WindowsArePlatforms = _settings.WindowsArePlatforms };
        LoadLibrary(initial: true);

        _msg = new MessageWindow();
        _msg.Tick += OnTick;
        _msg.Hotkey += id => _hotkeys!.Handle(id);
        _msg.ShowRequested += () => { SetHidden(false); Summon(); };

        _pacer = new FramePacer(_msg.Handle) { MaxFps = _settings.MaxFps };
        _hotkeys = new Hotkeys(_msg.Handle);
        RegisterHotkeys();

        CreateTray();
        SpawnInitialPets();
        StartJobs();

        _scanner = new DesktopScanner(_ui, OnSnapshot)
        {
            DpiScale = PrimaryDpiScale(),
            IconImageScale = _settings.IconCalibration.ImageScale,
            IconOffsetX = _settings.IconCalibration.OffsetX,
            IconOffsetY = _settings.IconCalibration.OffsetY,
            ReadIcons = _settings.IconsArePlatforms || _settings.DebugOverlay,
            ReadWindows = _settings.WindowsArePlatforms,
        };
        _scanner.Start();

        _watcher = new PetLibraryWatcher(LibraryFolders(), _ui, () => LoadLibrary(initial: false));

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        if (_settings.DebugOverlay) SetDebugOverlay(true);
        ApplyVisibility();
        _pacer.Start();

        if (_settings.IsFirstRun)
            ShowBalloon("桌面寵物來了！", "右鍵點寵物或系統匣圖示可以打開選單。\n"
                + $"{_settings.Hotkeys.ToggleVisible}：隱藏/顯示　{_settings.Hotkeys.FocusMode}：專注模式\n"
                + $"{_settings.Hotkeys.Search}：搜尋檔案　把檔案拖到寵物身上：交給流程處理");
        _settings.Save();
    }

    // ───────── 寵物資料 ─────────

    private IEnumerable<string> LibraryFolders()
    {
        yield return AppPaths.BuiltInPets;
        yield return AppPaths.UserPets;
        foreach (var f in _settings.ExtraPetFolders) yield return Environment.ExpandEnvironmentVariables(f);
    }

    private void LoadLibrary(bool initial)
    {
        var lib = PetLibrary.Load(LibraryFolders());
        foreach (var d in lib.Diagnostics) Log.Warn(d.ToString());

        if (initial)
        {
            _library = lib;
            if (!lib.Playable.Any())
                MessageBox.Show($"找不到任何寵物定義。\n\n內建寵物資料夾：{AppPaths.BuiltInPets}", "DesktopPet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 熱重載：有錯誤的寵物保留舊版本，其餘套用新定義
        var broken = lib.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.PetId).ToHashSet();
        int reloaded = 0;
        foreach (var h in _pets)
        {
            var id = h.Pet.Def.Id;
            if (broken.Contains(id) || broken.Contains(h.Pet.Def.Extends ?? "")) continue;
            if (lib.Get(id) is { } def)
            {
                h.Reload(def);
                reloaded++;
            }
        }
        _library = lib;
        _thumbs.Clear(); // 舊縮圖可能還掛在開著的選單上，交給 GC 回收
        RebuildPetMenus();
        var firstError = lib.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error);
        if (firstError != null)
            ShowBalloon("寵物定義有錯誤", firstError.ToString(), ToolTipIcon.Warning);
        Log.Info($"熱重載：{reloaded} 隻寵物已更新，{broken.Count} 個定義有錯誤");
    }

    // ───────── 寵物管理 ─────────

    private void SpawnInitialPets()
    {
        if (_settings.Pets.Count == 0 && _settings.IsFirstRun)
        {
            foreach (var id in new[] { "bobo", "mochi", "wisp" })
                if (_library.Get(id) != null) _settings.Pets.Add(new AppSettings.PetEntry { Id = id });
            if (_settings.Pets.Count == 0 && _library.Playable.FirstOrDefault() is { } any)
                _settings.Pets.Add(new AppSettings.PetEntry { Id = any.Id });
        }
        var floorWidth = _world.Bounds.Width;
        int n = _settings.Pets.Count, i = 0;
        foreach (var entry in _settings.Pets.ToList())
        {
            var def = _library.Get(entry.Id);
            if (def == null)
            {
                Log.Warn($"找不到寵物「{entry.Id}」，略過");
                continue;
            }
            var primary = Screen.PrimaryScreen!.WorkingArea;
            double x = primary.Left + primary.Width * (0.25 + 0.5 * (i + 0.5) / Math.Max(1, n));
            AddHost(def, entry, x);
            i++;
        }
    }

    private PetHost AddHost(PetDefinition def, AppSettings.PetEntry entry, double x, bool temporary = false)
    {
        var host = new PetHost(def, _world, entry, PixelScaleFor(entry), _seed.Next()) { Temporary = temporary };
        host.Pet.PlaceOnFloor(x);
        host.MenuRequested += ShowPetMenu;
        host.FilesDragHover += OnFilesDragHover;
        host.FilesDropped += OnFilesDropped;
        host.CanAcceptDrop = () => !_settings.FocusMode;
        host.Released = OnPetReleased;
        host.Window.ClickThrough = _settings.FocusMode;
        if (_settings.FocusMode) host.Pet.ForcedSleep = true;
        host.Pet.Area = AreaOf(entry);
        // 住在資料夾裡的寵物：等那個資料夾打開才出現
        host.Pet.HomeKey = WindowSurface.KeyOf(entry.Home);
        host.Away = host.Pet.IsResident;
        _pets.Add(host);
        RegisterWorker(host);
        if (IsVisible && !host.Away) host.Window.Show();
        return host;
    }

    public void AddPet(string id)
    {
        var def = _library.Get(id);
        if (def == null) return;
        var entry = new AppSettings.PetEntry { Id = id };
        _settings.Pets.Add(entry);
        var host = AddHost(def, entry, CursorPos().X);
        // 從滑鼠位置掉下來
        DropAt(host, CursorPos());
        if (_settings.Hidden) SetHidden(false);
        _settings.Save();
        RebuildPetMenus();
    }

    public void RemovePet(PetHost host)
    {
        UnregisterWorker(host);
        _pets.Remove(host);
        _settings.Pets.Remove(host.Entry);
        host.Dispose();
        _settings.Save();
        RebuildPetMenus();
    }

    public void ChangePet(PetHost host, string id)
    {
        var def = _library.Get(id);
        if (def == null) return;
        host.Entry.Id = id;
        host.Reload(def);
        host.Window.Text = def.Name;
        _settings.Save();
        RebuildPetMenus();
    }

    /// <summary>大小等級 → 每個美術像素在螢幕上幾個像素（依主螢幕 DPI）。</summary>
    private int PixelScaleFor(AppSettings.PetEntry entry)
    {
        int level = Math.Clamp(entry.Size ?? _settings.Size, -1, 2);
        double basis = 3 * PrimaryDpiScale();
        return Math.Max(1, (int)Math.Round(basis * (1 + level / 3.0), MidpointRounding.AwayFromZero));
    }

    public void SetSize(PetHost? host, int level)
    {
        if (host != null) host.Entry.Size = level;
        else
        {
            _settings.Size = level;
            foreach (var h in _pets) h.Entry.Size = null;
        }
        foreach (var h in _pets) h.SetPixelScale(PixelScaleFor(h.Entry));
        _settings.Save();
    }

    /// <summary>一隻寵物的一格。回傳 true = 牠在睡覺（或不在桌面上），影格率可以降低。</summary>
    private bool FramePet(PetHost h, double now, double dt, Vec2 cursor, double opacity)
    {
        var pet = h.Pet;
        if (!UpdatePresence(h, now)) // 住在資料夾裡、但資料夾沒開著
        {
            HideBubble(h);
            return true;
        }
        SyncWork(h);
        // 專注模式時，剛好在空中的寵物落地後也要睡
        if (_settings.FocusMode && !pet.Asleep && !pet.IsBusyInAir && !h.IsDragging && !pet.MakingWay && pet.Brain.CurrentName != "sleep(dnd)")
        {
            pet.ForcedSleep = false;
            pet.ForcedSleep = true;
        }
        UpdateHold(h, now, cursor);
        h.Update(dt, cursor);
        // 行為出錯：寵物已經自己改做別的事了，這裡只寫記錄（同一個錯誤不重複寫）
        if (pet.Brain.TakeError() is { } err) LogPetError(h, "行為「" + err.Where + "」", err.Error, now);
        ApplyPassThrough(h);
        long p0 = Stopwatch.GetTimestamp();
        h.Present(opacity * pet.Fade);
        KeepZOrder(h, now);
        UpdateBubble(h, now, cursor);
        _perfPresentSum += Stopwatch.GetElapsedTime(p0).TotalMilliseconds;
        return pet.Asleep && !h.IsDragging;
    }

    /// <summary>更新某隻寵物時出錯：寫記錄；連續好幾格都出錯就讓牠重新開始（停掉在做的事、放回家或地板上）。</summary>
    private void PetFailed(PetHost h, Exception ex, double now)
    {
        LogPetError(h, "更新", ex, now);
        if (++h.Failures < 5) return;
        h.Failures = 0;
        try
        {
            var pet = h.Pet;
            Log.Warn($"寵物「{pet.Def.Name}」一直出錯，重新開始：{pet}");
            if (!(pet.IsResident && pet.ArriveHome())) pet.Recover();
        }
        catch (Exception again) { LogPetError(h, "重新開始", again, now); }
    }

    private readonly Dictionary<string, double> _petErrorLogged = new();

    private void LogPetError(PetHost h, string where, Exception ex, double now)
    {
        string state;
        try { state = h.Pet.ToString(); } catch { state = h.Pet.Def.Id; }
        // 同一隻、同一個地方、同一個錯誤：一分鐘寫一次就好
        var key = $"{h.WorkerKey}|{where}|{ex.GetType().Name}|{ex.Message}";
        if (_petErrorLogged.TryGetValue(key, out var at) && now - at < 60) return;
        _petErrorLogged[key] = now;
        if (_petErrorLogged.Count > 200) _petErrorLogged.Clear();
        Log.Error($"寵物「{h.Pet.Def.Name}」{where}出錯（{state}）", ex);
    }

    private void DropAt(PetHost host, Vec2 p)
    {
        var pet = host.Pet;
        double x = MathX.ClampOrMiddle(p.X, _world.Bounds.Left + pet.HalfWidth, _world.Bounds.Right - pet.HalfWidth);
        double y = Math.Max(_world.Bounds.Top + pet.BodyHeight, p.Y + pet.BodyHeight * 0.6);
        pet.Warp(new Vec2(x, y));
        pet.BeginDrag(new Vec2(x, y));
        pet.EndDrag(Vec2.Zero);
    }

    /// <summary>把所有寵物叫到滑鼠旁邊。</summary>
    public void Summon()
    {
        var c = CursorPos();
        double now = _clock.Elapsed.TotalSeconds;
        var here = _pets.Where(h => !h.Away).ToList(); // 資料夾沒開著的寵物叫不過來
        foreach (var h in here) h.FrontUntil = now + 15; // 叫過來的寵物在最上層待一下，讓你看得到
        for (int i = 0; i < here.Count; i++)
        {
            var h = here[i];
            double dx = (i - (here.Count - 1) / 2.0) * h.Pet.HalfWidth * 2.6;
            DropAt(h, new Vec2(c.X + dx, c.Y));
        }
    }

    // ───────── 顯示狀態 ─────────

    private bool IsVisible => !_settings.Hidden && !(_settings.HideWhenFullscreen && _fullscreen);

    public void SetHidden(bool hidden)
    {
        _settings.Hidden = hidden;
        ApplyVisibility();
        UpdateTrayChecks();
        _settings.Save();
    }

    private void ApplyVisibility()
    {
        bool visible = IsVisible;
        if (visible == _shown) return;
        _shown = visible;
        foreach (var h in _pets)
        {
            if (visible && !h.Away) h.Window.Show();
            else h.Window.Hide();
        }
        if (_overlay != null) _overlay.Visible = visible;
        if (!visible) HideAllBubbles();
        // 看不見的時候整個停下來（不耗 CPU）
        _pacer.Enabled = visible;
        _lastFrame = _clock.Elapsed.TotalSeconds;
    }

    public void SetFocusMode(bool on)
    {
        _settings.FocusMode = on;
        foreach (var h in _pets)
        {
            h.Window.ClickThrough = on;
            h.Pet.ForcedSleep = on;
        }
        UpdateTrayChecks();
        _settings.Save();
    }

    // ───────── 每一格 ─────────

    private void OnTick()
    {
        long start = Stopwatch.GetTimestamp();
        // 節拍送出到這裡被處理，中間等了多久（UI 執行緒在忙別的事時會變大）
        double latency = (start - _pacer.LastPostTimestamp) * 1000.0 / Stopwatch.Frequency;
        if (latency is >= 0 and < 5000)
        {
            _perfLatSum += latency;
            _perfLatMax = Math.Max(_perfLatMax, latency);
        }
        try { Frame(); }
        catch (Exception ex)
        {
            // 同樣的錯誤不要每一格都寫一次
            var key = ex.GetType().Name + ex.Message;
            if (key != _lastFrameError || ++_frameErrorCount % 600 == 0) Log.Error("Frame", ex);
            _lastFrameError = key;
        }
        finally
        {
            _pacer.Ack();
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _perfFrameSum += ms;
            _perfFrameMax = Math.Max(_perfFrameMax, ms);
            _perfFrames++;
        }
    }

    private void Frame()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - _lastFrame);
        _lastFrame = now;
        if (!_shown || dt <= 0) return;

        var cursor = CursorPos();
        _world.Cursor = cursor;
        _world.CursorKnown = true;
        int button = Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0 ? 0x02 : 0x01;
        _world.MouseButtonDown = Native.GetAsyncKeyState(button) < 0;
        UpdateTyping(now, dt, cursor);

        PollWindows(now);
        SyncWorkWindows(now);
        RefreshPetHandles();

        // 一起活動的寵物（住在資料夾裡、家沒開著的不算）：保持距離、撞到
        _world.SetPets(_pets.Where(h => !h.Away).Select(h => h.Pet));

        double opacity = _settings.FocusMode ? _settings.FocusOpacity : 1;
        bool allAsleep = _pets.Count > 0;
        foreach (var h in _pets)
        {
            // 每一隻各自處理錯誤：一隻出問題不會讓排在後面的寵物全部停格
            try
            {
                allAsleep &= FramePet(h, now, dt, cursor, opacity);
                h.Failures = 0;
            }
            catch (Exception ex) { PetFailed(h, ex, now); }
        }
        UpdateDragHint(now);

        // 全部睡著時降低影格率（省電）
        _pacer.MaxFps = allAsleep ? 20 : Math.Clamp(_settings.MaxFps, 30, 144);

        if (now - _lastTopmost > 3)
        {
            _lastTopmost = now;
            foreach (var h in _pets)
                if (h.Topmost && !h.Away) h.Window.BringToTopmost();
            KeepFeatureWindowsOnTop();
            KeepBubblesOnTop();
        }

        _perfAllAsleep = allAsleep;
        _frames++;
        if (now - _fpsTime >= 1)
        {
            _fps = _frames / (now - _fpsTime);
            SummarizePerf(now - _fpsTime);
            _frames = 0;
            _fpsTime = now;
        }

        if (_overlay != null && now - _lastOverlay > 0.5)
        {
            _lastOverlay = now;
            _perfOverlaySum += _overlay.LastPaintMs;
            _perfOverlayCount++;
            _overlay.UpdateScene(_world, _pets.Where(h => !h.Away).ToList(), DebugStatus());
        }
    }

    /// <summary>
    /// 每秒結算：節拍器送了幾次、UI 執行緒延遲多久才處理、每格花多久、更新視窗花多久、除錯圖層重畫花多久。
    /// FPS 偏低時，看哪一項大就知道卡在哪裡。
    /// </summary>
    private void SummarizePerf(double seconds)
    {
        int posted = _pacer.PostedCount;
        int n = Math.Max(1, _perfFrames);
        double ticks = (posted - _perfPostedAt) / seconds;
        _perfPostedAt = posted;
        _perfText = $"節拍 {ticks:0}/s（{_pacer.TimerKind}）　等待 平均 {_perfLatSum / n:0.0} 最大 {_perfLatMax:0} ms　"
            + $"每格 平均 {_perfFrameSum / n:0.0} 最大 {_perfFrameMax:0} ms（更新視窗 {_perfPresentSum / n:0.0} ms）"
            + (_perfOverlayCount > 0 ? $"　除錯圖層重畫 {_perfOverlaySum / _perfOverlayCount:0} ms" : "")
            + (SystemInformation.TerminalServerSession ? "　遠端桌面" : "");
        double now = _clock.Elapsed.TotalSeconds;
        if (_fps < 40 && !_perfAllAsleep && now - _perfLastLog > 60)
        {
            _perfLastLog = now;
            Log.Info($"效能偏低：FPS {_fps:0}　{_perfText}");
        }
        _perfFrameSum = _perfFrameMax = _perfPresentSum = _perfLatSum = _perfLatMax = _perfOverlaySum = 0;
        _perfFrames = _perfOverlayCount = 0;
    }

    private string DebugStatus()
    {
        var s = _lastSnapshot;
        var lines = new List<string>
        {
            $"DesktopPet 除錯　FPS {_fps:0}　寵物 {_pets.Count}　DPI {PrimaryDpiScale() * 100:0}%",
            $"螢幕 {string.Join("  ", _world.Screens.Select(x => $"{x.Bounds.Left:0},{x.Bounds.Top:0} {x.Bounds.Width:0}x{x.Bounds.Height:0} 工作區底 {x.WorkArea.Bottom:0}"))}",
            $"圖示 {_world.Icons.Count}（被擋 {_world.Icons.Count(i => i.Covered)}）　平台 {_world.Platforms.Count}　圖示當平台 {(_world.IconsArePlatforms ? "開" : "關")}",
            $"全螢幕 {(_fullscreen ? "是（" + _lastSnapshot?.FullscreenReason + "）" : "否")}　專注 {(_settings.FocusMode ? "開" : "關")}",
            TypingDebugLine(),
            _perfText,
        };
        if (s?.Error != null) lines.Add("圖示讀取錯誤：" + s.Error);
        lines.AddRange(WindowDebugLines());
        lines.AddRange(JobDebugLines());
        lines.AddRange(FlowDebugLines());
        if (s != null)
            foreach (var b in s.Blockers) lines.Add("擋住圖示：" + b);
        foreach (var icon in _world.Icons.Take(6))
            lines.Add($"  {icon.Name}  圖 {icon.ImageRect.Left:0},{icon.ImageRect.Top:0} {icon.ImageRect.Width:0}x{icon.ImageRect.Height:0}  格 {icon.ItemRect.Width:0}x{icon.ItemRect.Height:0}{(icon.Covered ? " 被擋" : "")}");
        return string.Join("\n", lines);
    }

    // ───────── 桌面狀態 ─────────

    private void OnSnapshot(DesktopSnapshot snap)
    {
        if (_disposed) return;
        _lastSnapshot = snap;
        // 螢幕/工作列變動
        var screens = ReadScreens();
        if (!screens.SequenceEqual(_world.Screens)) _world.SetScreens(screens);
        if (!SameIcons(_world.Icons, snap.Icons)) _world.SetIcons(snap.Icons);
        ApplyWindows(snap);

        if (_fullscreen != snap.Fullscreen)
        {
            _fullscreen = snap.Fullscreen;
            Log.Info(_fullscreen ? "偵測到全螢幕程式，寵物先躲起來：" + snap.FullscreenReason : "全螢幕程式結束");
            ApplyVisibility();
        }
    }

    private static bool SameIcons(IReadOnlyList<DesktopIcon> a, IReadOnlyList<DesktopIcon> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].ImageRect != b[i].ImageRect || a[i].Covered != b[i].Covered || a[i].Name != b[i].Name) return false;
        return true;
    }

    /// <summary>
    /// 讀螢幕。剛從待機醒來時 Windows 可能暫時回報 0 大小的螢幕或工作區：
    /// 0 大小的螢幕不算，工作區是空的就先用整個螢幕（醒來後會再讀幾次）。
    /// </summary>
    private static List<ScreenArea> ReadScreens()
    {
        var list = new List<ScreenArea>();
        foreach (var s in Screen.AllScreens)
        {
            var bounds = new RectD(s.Bounds.Left, s.Bounds.Top, s.Bounds.Right, s.Bounds.Bottom);
            if (bounds.IsEmpty) continue;
            var work = new RectD(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Right, s.WorkingArea.Bottom);
            list.Add(new ScreenArea(bounds, work.IsEmpty ? bounds : work));
        }
        return list;
    }

    /// <summary>從待機或休眠醒來：馬上重新讀螢幕與桌面，顯示器常常晚一點才穩定，所以 2 秒、10 秒後再各讀一次。</summary>
    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        _ui.Post(_ =>
        {
            if (_disposed) return;
            Log.Info("從待機醒來，重新讀取螢幕");
            RefreshScreens();
            foreach (int ms in new[] { 2000, 10000 })
            {
                var t = new System.Windows.Forms.Timer { Interval = ms };
                t.Tick += (_, _) => { t.Stop(); t.Dispose(); RefreshScreens(); };
                t.Start();
            }
        }, null);
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => _ui.Post(_ => RefreshScreens(), null);

    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.Desktop or Microsoft.Win32.UserPreferenceCategory.General)
            _ui.Post(_ => RefreshScreens(), null);
    }

    private void RefreshScreens()
    {
        if (_disposed) return;
        _world.SetScreens(ReadScreens());
        _dpi = PrimaryDpiScale();
        _scanner.DpiScale = _dpi;
        double now = _clock.Elapsed.TotalSeconds;
        foreach (var h in _pets)
        {
            try
            {
                h.SetPixelScale(PixelScaleFor(h.Entry));
                // 螢幕拔掉後跑到外面的寵物：拉回來
                if (!_world.Bounds.Inflate(-4, -4).Contains(h.Pet.Pos.X, h.Pet.Pos.Y - 1))
                    h.Pet.PlaceOnFloor(MathX.ClampOrMiddle(h.Pet.Pos.X, _world.Bounds.Left + 100, _world.Bounds.Right - 100));
            }
            catch (Exception ex) { PetFailed(h, ex, now); } // 一隻出錯不影響其他寵物
        }
        _scanner.Poke();
    }

    private static Vec2 CursorPos()
        => Native.GetCursorPos(out var p) ? new Vec2(p.X, p.Y) : Vec2.Zero;

    private static double PrimaryDpiScale()
    {
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Max(1, g.DpiX / 96.0);
        }
        catch { return 1; }
    }

    // ───────── 快捷鍵 ─────────

    private void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        var failed = new List<string>();
        void Reg(string spec, Action a)
        {
            if (!string.IsNullOrWhiteSpace(spec) && !_hotkeys.Register(spec, a)) failed.Add(spec);
        }
        Reg(_settings.Hotkeys.ToggleVisible, () => SetHidden(!_settings.Hidden));
        Reg(_settings.Hotkeys.FocusMode, () => SetFocusMode(!_settings.FocusMode));
        Reg(_settings.Hotkeys.Summon, () => { SetHidden(false); Summon(); });
        Reg(_settings.Hotkeys.Search, () => ShowSearch());
        Reg(_settings.Hotkeys.Processes, () => ShowProcesses());
        if (failed.Count > 0)
        {
            Log.Warn("快捷鍵註冊失敗（格式錯誤或已被其他程式使用）：" + string.Join(", ", failed));
            ShowBalloon("快捷鍵無法使用", string.Join(", ", failed) + " 已被其他程式佔用，可在 settings.json 修改。", ToolTipIcon.Warning);
        }
    }

    // ───────── 除錯 ─────────

    public void SetDebugOverlay(bool on)
    {
        _settings.DebugOverlay = on;
        _scanner.ReadIcons = _settings.IconsArePlatforms || on;
        if (on && _overlay == null)
        {
            _overlay = new DebugOverlay();
            if (_shown) _overlay.Show();
        }
        else if (!on && _overlay != null)
        {
            _overlay.Close();
            _overlay.Dispose();
            _overlay = null;
        }
        UpdateTrayChecks();
        _settings.Save();
    }

    public void SetIconsArePlatforms(bool on)
    {
        _settings.IconsArePlatforms = on;
        _world.IconsArePlatforms = on;
        _world.Rebuild();
        _scanner.ReadIcons = on || _settings.DebugOverlay;
        UpdateTrayChecks();
        _settings.Save();
    }

    public void SetHideWhenFullscreen(bool on)
    {
        _settings.HideWhenFullscreen = on;
        ApplyVisibility();
        UpdateTrayChecks();
        _settings.Save();
    }

    // ───────── 結束 ─────────

    public void Quit() => ExitThread();

    protected override void ExitThreadCore()
    {
        // 結束的過程卡住（某個 Dispose 不回來）時，行程不能一直留著
        ExitGuard.Arm(TimeSpan.FromSeconds(10), "結束");
        Shutdown();
        base.ExitThreadCore();
    }

    /// <summary>
    /// 收拾所有東西。每一步各自 try/catch：一步丟出例外不能讓後面的步驟（尤其是系統匣圖示、訊息迴圈）
    /// 被跳過，不然程式會變成「看不到、卻還在跑」。
    /// </summary>
    private void Shutdown()
    {
        if (_disposed) return;
        _disposed = true;
        Log.Info("結束");
        Step("系統事件", () =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        });
        Step("設定", _settings.Save);
        Step("功能", ShutdownFeatures);
        Step("工作", ShutdownJobs);
        Step("保持電腦醒著", ShutdownKeepAwake);
        Step("寵物工作室", () => _studio?.Close());
        Step("畫面更新", _pacer.Dispose);
        Step("桌面掃描", _scanner.Dispose);
        Step("寵物資料夾", _watcher.Dispose);
        Step("快捷鍵", _hotkeys.Dispose);
        Step("打字偵測", _typingWatcher.Dispose);
        Step("系統匣圖示", () =>
        {
            _tray.Visible = false;
            _tray.Dispose();
        });
        foreach (var h in _pets) Step("寵物", h.Dispose);
        _pets.Clear();
        Step("除錯圖層", () => _overlay?.Dispose());
        Step("提示", () => _hint?.Dispose());
        Step("訊息視窗", _msg.Dispose);

        static void Step(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { Log.Error("結束：" + what, ex); }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Shutdown();
        base.Dispose(disposing);
    }
}

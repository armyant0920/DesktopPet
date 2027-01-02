using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App;

/// <summary>系統匣圖示與所有右鍵選單。</summary>
internal sealed partial class PetApp
{
    private NotifyIcon _tray = null!;
    private ContextMenuStrip _trayMenu = null!;
    private ToolStripMenuItem _miVisible = null!, _miFocus = null!, _miIcons = null!, _miWindows = null!, _miFullscreen = null!, _miAutostart = null!, _miDebug = null!;
    private ToolStripMenuItem _miAdd = null!, _miPets = null!, _miSize = null!;
    private readonly Dictionary<string, Image> _thumbs = new();
    private ContextMenuStrip? _petMenu;
    /// <summary>開著右鍵選單的寵物（選單開著時牠停下來等你選）。</summary>
    private PetHost? _petMenuHost;

    private void CreateTray()
    {
        _trayMenu = new ContextMenuStrip { ShowImageMargin = true };
        var header = new ToolStripMenuItem("DesktopPet 桌面寵物") { Enabled = false };
        _miVisible = Item("顯示寵物", () => SetHidden(!_settings.Hidden), _settings.Hotkeys.ToggleVisible);
        _miFocus = Item("專注模式（睡覺、不擋滑鼠）", () => SetFocusMode(!_settings.FocusMode), _settings.Hotkeys.FocusMode);
        var miSummon = Item("叫過來", () => { SetHidden(false); Summon(); }, _settings.Hotkeys.Summon);
        _miAdd = new ToolStripMenuItem("新增寵物");
        var miStudio = Item("寵物工作室（做新寵物、改顏色和個性）…", () => ShowStudio());
        _miPets = new ToolStripMenuItem("我的寵物");
        _miSize = new ToolStripMenuItem("大小（全部）");
        foreach (var (level, label) in AppSettings.SizeLevels)
            _miSize.DropDownItems.Add(Item(label, () => SetSize(null, level)));

        var miSearch = Item("搜尋檔案…", () => ShowSearch(), _settings.Hotkeys.Search);
        var miMemory = Item("程式與連接埠…", () => ShowProcesses(), _settings.Hotkeys.Processes);
        miMemory.ToolTipText = "比工作管理員好找：搜尋名稱、PID、視窗標題、命令列、連接埠，強制結束關不掉的程式。";
        var miFileTools = Item("整理檔案（全部重新命名、找重複）…", () => ShowFileTools());
        miFileTools.ToolTipText = "把資料夾裡的檔案照規則全部改名避免撞名，或比對內容找出相同的檔案。不刪除，可以復原。";

        var settings = new ToolStripMenuItem("設定");
        _miIcons = Item("可以站在桌面圖示上", () => SetIconsArePlatforms(!_settings.IconsArePlatforms));
        _miWindows = Item("和資料夾視窗互動（爬上去、住進資料夾）", () => SetWindowsArePlatforms(!_settings.WindowsArePlatforms));
        _miFullscreen = Item("全螢幕程式執行時自動隱藏", () => SetHideWhenFullscreen(!_settings.HideWhenFullscreen));
        _miOnTop = Item("寵物永遠在最上層（會擋到視窗）", () => SetAlwaysOnTop(!_settings.AlwaysOnTop));
        _miOnTop.ToolTipText = "關著（建議）：寵物平常待在桌面這一層，你在用的視窗都在牠前面；"
            + "叫你、被你拖著、「叫過來」時才到最上層。";
        _miMakeWay = Item("打字時讓路（寵物在最上層時）", () => SetMakeWayWhileTyping(!_settings.MakeWayWhileTyping));
        _miMakeWay.ToolTipText = "擋到正在打字的地方的寵物變淡、走開。只看「有沒有在打字」和文字游標的位置，不會讀取或記錄按了哪些鍵。";
        _miAutostart = Item("開機時自動啟動", () =>
        {
            try { Autostart.Set(!Autostart.IsEnabled); } catch (Exception ex) { Log.Error("Autostart", ex); }
            UpdateTrayChecks();
        });
        settings.DropDownItems.AddRange(new ToolStripItem[]
        {
            _miOnTop, _miMakeWay, _miIcons, _miWindows, _miFullscreen, _miAutostart, new ToolStripSeparator(),
            Item("開啟設定檔 settings.json", () => { _settings.Save(); OpenPath(AppPaths.SettingsFile); }),
        });

        var dev = new ToolStripMenuItem("開發者 / 編輯寵物");
        _miDebug = Item("顯示除錯圖層（平台、圖示框線）", () => SetDebugOverlay(!_settings.DebugOverlay));
        dev.DropDownItems.AddRange(new ToolStripItem[]
        {
            _miDebug,
            Item("寵物工作室…", () => ShowStudio()),
            Item("重新載入寵物定義", () => LoadLibrary(initial: false)),
            new ToolStripSeparator(),
            Item("開啟內建寵物資料夾", () => OpenPath(AppPaths.BuiltInPets)),
            Item("開啟我的寵物資料夾", () => { Directory.CreateDirectory(AppPaths.UserPets); OpenPath(AppPaths.UserPets); }),
            Item("開啟記錄檔", () => OpenPath(Log.FilePath)),
        });

        _trayMenu.Items.AddRange(new ToolStripItem[]
        {
            header, new ToolStripSeparator(),
            _miVisible, _miFocus, miSummon, new ToolStripSeparator(),
            JobsTrayMenu(), Item("便利貼…", () => _ui.Post(_ => { if (!_disposed) ShowNotesPanel(null); }, null)), FlowsTrayMenu(), KeepAwakeTrayMenu(), miSearch, miFileTools, miMemory, new ToolStripSeparator(),
            _miAdd, _miPets, _miSize, AreaMenuAll(), miStudio, new ToolStripSeparator(),
            settings, dev, new ToolStripSeparator(),
            Item("結束", Quit),
        });
        _trayMenu.Opening += (_, _) => { RebuildPetMenus(); UpdateTrayChecks(); };

        Icon icon;
        try
        {
            var def = _library.Get("bobo") ?? _library.Playable.FirstOrDefault();
            icon = def != null ? IconFactory.ToIcon(IconFactory.Render(def, 32)) : SystemIcons.Application;
        }
        catch (Exception ex)
        {
            Log.Error("產生系統匣圖示失敗", ex);
            icon = SystemIcons.Application;
        }
        _tray = new NotifyIcon
        {
            Icon = icon,
            Text = "DesktopPet 桌面寵物",
            ContextMenuStrip = _trayMenu,
            Visible = true,
        };
        // 左鍵：控制面板（右鍵仍然是完整的選單）
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            try { TogglePanel(); }
            catch (Exception ex) { Log.Error("控制面板", ex); }
        };
        RebuildPetMenus();
        UpdateTrayChecks();
    }

    private static ToolStripMenuItem Item(string text, Action onClick, string? shortcut = null)
    {
        var mi = new ToolStripMenuItem(text);
        if (!string.IsNullOrWhiteSpace(shortcut)) mi.ShortcutKeyDisplayString = shortcut;
        mi.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { Log.Error("選單動作失敗：" + text, ex); }
        };
        return mi;
    }

    private Image? Thumb(PetDefinition def)
    {
        if (_thumbs.TryGetValue(def.Id, out var img)) return img;
        try
        {
            int size = Math.Max(16, (int)Math.Round(16 * PrimaryDpiScale()));
            img = IconFactory.Render(def, size);
        }
        catch (Exception ex)
        {
            Log.Error("產生縮圖失敗：" + def.Id, ex);
            img = null;
        }
        if (img != null) _thumbs[def.Id] = img;
        return img;
    }

    private void RebuildPetMenus()
    {
        if (_miAdd == null) return;

        _miAdd.DropDownItems.Clear();
        foreach (var def in _library.Playable)
        {
            var id = def.Id;
            var mi = Item(def.Name, () => AddPet(id));
            mi.Image = Thumb(def);
            mi.ToolTipText = def.Description;
            _miAdd.DropDownItems.Add(mi);
        }

        _miPets.DropDownItems.Clear();
        foreach (var h in _pets)
        {
            var host = h;
            string label = h.Pet.Def.Name + (h.Temporary ? "（小幫手）" : "");
            if (h.Pet.IsResident)
                label += $"（住在「{FolderName(h.Entry.Home)}」{(h.Away ? "，資料夾沒開" : "")}）";
            var mi = new ToolStripMenuItem(label) { Image = Thumb(h.Pet.Def) };
            // 找到牠：住在資料夾裡的打開那個資料夾（資料夾沒開時這是叫牠出來的唯一方法）
            var find = Item(h.Pet.IsResident ? $"打開「{FolderName(h.Entry.Home)}」{(h.Away ? "叫牠出來" : "")}" : "在哪裡？（到最前面來）", () => ShowPet(host));
            if (h.Away) find.Font = _boldMenuFont ??= new Font(find.Font, FontStyle.Bold);
            mi.DropDownItems.Add(find);
            mi.DropDownItems.Add(new ToolStripSeparator());
            mi.DropDownItems.AddRange(PetActions(host).ToArray());
            _miPets.DropDownItems.Add(mi);
        }
        _miPets.Enabled = _pets.Count > 0;
    }

    private Font? _boldMenuFont;

    /// <summary>針對單一寵物的動作（寵物右鍵選單、系統匣子選單共用）。</summary>
    private IEnumerable<ToolStripItem> PetActions(PetHost host)
    {
        var pet = host.Pet;
        yield return Item(pet.Asleep ? "叫醒" : "戳一下", () => pet.Click());
        if (!pet.Asleep)
            yield return Item("去睡覺", () => pet.Brain.Run(pet, new SleepBehavior { Config = new BehaviorConfig { Name = "sleep" } }));

        var change = new ToolStripMenuItem("換成");
        foreach (var def in _library.Playable)
        {
            var id = def.Id;
            var mi = Item(def.Name, () => ChangePet(host, id));
            mi.Image = Thumb(def);
            mi.Checked = id == pet.Def.Id;
            change.DropDownItems.Add(mi);
        }
        yield return change;

        var size = new ToolStripMenuItem("大小");
        var follow = Item("跟隨全部", () => { host.Entry.Size = null; SetSize(null, _settings.Size); });
        follow.Checked = host.Entry.Size == null;
        size.DropDownItems.Add(follow);
        foreach (var (level, label) in AppSettings.SizeLevels)
        {
            var mi = Item(label, () => SetSize(host, level));
            mi.Checked = host.Entry.Size == level;
            size.DropDownItems.Add(mi);
        }
        yield return size;
        yield return AreaMenu(host);
        yield return HomeMenu(host);
        yield return Item("編輯這隻…（寵物工作室）", () => ShowStudio(pet.Def.Id));
        yield return Item("移除這隻", () => RemovePet(host));
    }

    /// <summary>「住進資料夾」：列出現在開著的資料夾視窗；住在資料夾裡的寵物還可以搬回桌面。</summary>
    private ToolStripMenuItem HomeMenu(PetHost host)
    {
        var pet = host.Pet;
        var menu = new ToolStripMenuItem(pet.IsResident ? "搬家" : "住進資料夾");
        if (!_settings.WindowsArePlatforms)
        {
            menu.DropDownItems.Add(Item("（要先在「設定」打開「和資料夾視窗互動」）", () => SetWindowsArePlatforms(true)));
        }
        else
        {
            var seen = new HashSet<string>();
            foreach (var w in _world.Windows)
            {
                if (!w.Visible || w.FolderKey is not { } key || !seen.Add(key)) continue;
                var win = w;
                var mi = Item($"「{win.Title}」", () => MoveIn(host, win));
                mi.ToolTipText = win.FolderPath;
                mi.Checked = key == pet.HomeKey;
                menu.DropDownItems.Add(mi);
            }
            if (menu.DropDownItems.Count == 0)
                menu.DropDownItems.Add(new ToolStripMenuItem("（先打開一個資料夾視窗）") { Enabled = false });
            menu.DropDownItems.Add(new ToolStripMenuItem("也可以直接把寵物拖進資料夾視窗裡放開") { Enabled = false });
        }
        if (pet.IsResident)
        {
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(Item("搬回桌面", () => MoveOut(host)));
        }
        return menu;
    }

    private void ShowPetMenu(PetHost host)
    {
        _petMenu?.Dispose();
        var menu = new ContextMenuStrip { ShowImageMargin = true };
        var title = new ToolStripMenuItem(host.Pet.Def.Name) { Enabled = false, Image = Thumb(host.Pet.Def) };
        menu.Items.Add(title);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(JobMenu(host));
        // 等選單關好再打開：選單關閉時會把焦點還給寵物
        menu.Items.Add(Item("記一下…", () => _ui.Post(_ => { if (!_disposed) ShowNoteInput(host); }, null)));
        if (host.Pet.IsResident && host.Entry.Home is { } home)
        {
            // 住在資料夾裡：功能都只針對這個資料夾
            string name = FolderName(home);
            menu.Items.Add(Item($"在「{name}」裡找檔案…", () => ShowSearch(host, home)));
            menu.Items.Add(Item($"打開「{name}」", () => OpenPath(home)));
            menu.Items.Add(Item($"整理「{name}」（重新命名、找重複）…", () => ShowFileTools(home, host: host)));
            menu.Items.Add(Item("搜尋所有檔案…", () => ShowSearch(host), _settings.Hotkeys.Search));
        }
        else
        {
            menu.Items.Add(Item("幫我找檔案…", () => ShowSearch(host), _settings.Hotkeys.Search));
            menu.Items.Add(Item("整理檔案（重新命名、找重複）…", () => ShowFileTools(host: host)));
        }
        menu.Items.Add(Item("程式與連接埠…", () => ShowProcesses(), _settings.Hotkeys.Processes));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.AddRange(PetActions(host).ToArray());
        menu.Items.Add(new ToolStripSeparator());
        var add = new ToolStripMenuItem("新增寵物");
        foreach (var def in _library.Playable)
        {
            var id = def.Id;
            var mi = Item(def.Name, () => AddPet(id));
            mi.Image = Thumb(def);
            add.DropDownItems.Add(mi);
        }
        menu.Items.Add(add);
        menu.Items.Add(Item("隱藏全部", () => SetHidden(true), _settings.Hotkeys.ToggleVisible));
        menu.Items.Add(Item("專注模式", () => SetFocusMode(true), _settings.Hotkeys.FocusMode));
        _petMenu = menu;
        _petMenuHost = host;
        menu.Closed += (_, _) => { if (_petMenu == menu) _petMenuHost = null; };
        // 寵物視窗不會取得焦點；先讓它成為前景，點選單外面時選單才會自動關閉
        Native.SetForegroundWindow(host.Window.Handle);
        menu.Show(Control.MousePosition);
    }

    private void UpdateTrayChecks()
    {
        if (_miVisible == null) return;
        _miVisible.Checked = !_settings.Hidden;
        _miFocus.Checked = _settings.FocusMode;
        _miIcons.Checked = _settings.IconsArePlatforms;
        _miWindows.Checked = _settings.WindowsArePlatforms;
        _miFullscreen.Checked = _settings.HideWhenFullscreen;
        _miOnTop.Checked = _settings.AlwaysOnTop;
        _miMakeWay.Checked = _settings.MakeWayWhileTyping;
        _miMakeWay.Enabled = _settings.AlwaysOnTop;
        _miDebug.Checked = _settings.DebugOverlay;
        try { _miAutostart.Checked = Autostart.IsEnabled; } catch { _miAutostart.Enabled = false; }
        for (int i = 0; i < _miSize.DropDownItems.Count; i++)
            ((ToolStripMenuItem)_miSize.DropDownItems[i]).Checked = AppSettings.SizeLevels[i].Level == _settings.Size;
        _tray.Text = _settings.Hidden ? "DesktopPet（已隱藏）" : _settings.FocusMode ? "DesktopPet（專注模式）" : "DesktopPet 桌面寵物";
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try { _tray?.ShowBalloonTip(5000, title, text.Length > 250 ? text[..250] + "…" : text, icon); }
        catch (Exception ex) { Log.Error("ShowBalloon", ex); }
    }

    private static void OpenPath(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                MessageBox.Show("找不到：" + path, "DesktopPet");
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("OpenPath " + path, ex); }
    }
}

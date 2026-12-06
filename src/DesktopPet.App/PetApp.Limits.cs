using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App;

/// <summary>
/// 寵物的規矩：打字時讓路（只在「寵物永遠在最上層」時需要）、活動範圍。
/// 判斷與行為都在 Core（<see cref="TypingTracker"/>、<see cref="TypingZone"/>、Pet.Area、MakeWayBehavior），
/// 這裡只負責找出打字的位置（<see cref="TypingWatcher"/>）、套用透明度與滑鼠穿透、選單與設定。
/// </summary>
internal sealed partial class PetApp
{
    private readonly TypingWatcher _typingWatcher = new();
    private readonly TypingTracker _typing = new();
    private double _dpi = PrimaryDpiScale();
    private ToolStripMenuItem _miMakeWay = null!, _miOnTop = null!;

    /// <summary>
    /// 每一格：有沒有在打字、在哪裡 → World.KeepClear。
    /// 寵物平常在視窗後面（預設）時不會擋到你打字：整個不跑（連分辨滾輪的背景執行緒都停掉）。
    /// </summary>
    private void UpdateTyping(double now, double dt, Vec2 cursor)
    {
        if (!MakesWay || !IsVisible || _pets.Count == 0)
        {
            if (_typing.Active) _typing.Clear();
            _world.KeepClear = null;
            if (!MakesWay) _typingWatcher.Pause();
            return;
        }
        _typing.Linger = Math.Clamp(_settings.TypingLinger, 1, 30);
        if (_typingWatcher.Poll(now, cursor, _dpi) is var (zone, source)) _typing.Typed(zone, source);
        _typing.Update(dt);
        _world.KeepClear = _typing.Zone;
        _world.KeepClearOpacity = Math.Clamp(_settings.TypingOpacity, 0.05, 1);
    }

    /// <summary>讓路中的寵物：滑鼠穿透（點下去會點到下面的輸入框）。</summary>
    private void ApplyPassThrough(PetHost h)
        => h.Window.ClickThrough = _settings.FocusMode || h.Pet.InTheWay || h.Pet.Fade < 0.95;

    /// <summary>打字時讓路有沒有在動作：寵物在最上層、而且設定開著。</summary>
    private bool MakesWay => _settings.AlwaysOnTop && _settings.MakeWayWhileTyping;

    private string TypingDebugLine()
        => !_settings.AlwaysOnTop ? $"寵物平常在桌面這一層（{(_desktopHost != IntPtr.Zero ? Native.ClassNameOf(_desktopHost) : "找不到桌面，留在最上層")}）；打字讓路不需要"
        : $"寵物永遠在最上層　打字讓路 {(_settings.MakeWayWhileTyping ? "開" : "關")}"
           + (_typingWatcher.KnowsWheel ? "" : "（分不出捲動）")
           + (_typing.Active ? $"　讓開中（再 {_typing.Remaining:0.0} 秒）" : "")
           + $"　{_typingWatcher.LastInfo}";

    /// <summary>寵物永遠在最上層（舊的做法）或平常待在桌面這一層。</summary>
    private void SetAlwaysOnTop(bool on)
    {
        _settings.AlwaysOnTop = on;
        _settings.Save();
        foreach (var h in _pets)
        {
            h.Topmost = !on; // 下一格一定重新調整
            h.ZFixedAt = -1;
        }
        ApplyFeatureWindowLayer();
        UpdateTrayChecks();
    }

    private void SetMakeWayWhileTyping(bool on)
    {
        _settings.MakeWayWhileTyping = on;
        _settings.Save();
        UpdateTrayChecks();
    }

    // ───────── 活動範圍 ─────────

    private static Range2? AreaOf(AppSettings.PetEntry e)
        => e.AreaLeft is { } l && e.AreaRight is { } r && double.IsFinite(l) && double.IsFinite(r) && r > l ? new Range2(l, r) : null;

    private enum AreaPreset { Near, Left, Right }

    /// <summary>寵物所在螢幕的左側／右側三成，或目前位置附近（左右各約 300 像素）。</summary>
    private Range2 AreaFor(PetHost host, AreaPreset preset)
    {
        var pet = host.Pet;
        var screen = _world.ScreenAt(pet.Pos.X, pet.Pos.Y - 1) ?? _world.ScreenAt(pet.Pos.X, _world.Bounds.CenterY);
        var b = screen?.WorkArea ?? _world.Bounds;
        double side = Math.Max(b.Width * 0.3, pet.HalfWidth * 6);
        return preset switch
        {
            AreaPreset.Left => new Range2(b.Left, b.Left + side),
            AreaPreset.Right => new Range2(b.Right - side, b.Right),
            _ => new Range2(Math.Max(b.Left, pet.Pos.X - 300 * _dpi), Math.Min(b.Right, pet.Pos.X + 300 * _dpi)),
        };
    }

    private void SetArea(PetHost host, Range2? area, bool save = true)
    {
        host.Entry.AreaLeft = area?.Min;
        host.Entry.AreaRight = area?.Max;
        host.Pet.Area = area;
        if (area != null && !host.Away) host.Pet.React("area", "sparkle", "happy");
        if (save) _settings.Save();
    }

    private void SetAreaForAll(AreaPreset? preset)
    {
        foreach (var h in _pets) SetArea(h, preset is { } p ? AreaFor(h, p) : null, save: false);
        _settings.Save();
    }

    /// <summary>寵物選單裡的「活動範圍」。</summary>
    private ToolStripMenuItem AreaMenu(PetHost host)
    {
        var menu = new ToolStripMenuItem("活動範圍");
        var current = AreaOf(host.Entry);
        if (current is { } a)
            menu.DropDownItems.Add(new ToolStripMenuItem($"目前：螢幕 x {a.Min:0}～{a.Max:0}") { Enabled = false });
        menu.DropDownItems.Add(Item("待在這附近", () => SetArea(host, AreaFor(host, AreaPreset.Near))));
        menu.DropDownItems.Add(Item("待在螢幕左側", () => SetArea(host, AreaFor(host, AreaPreset.Left))));
        menu.DropDownItems.Add(Item("待在螢幕右側", () => SetArea(host, AreaFor(host, AreaPreset.Right))));
        menu.DropDownItems.Add(new ToolStripSeparator());
        var free = Item("不限範圍", () => SetArea(host, null));
        free.Checked = current == null;
        menu.DropDownItems.Add(free);
        if (host.Pet.IsResident)
            menu.DropDownItems.Add(new ToolStripMenuItem("（住在資料夾裡：家開著的時候以家為主）") { Enabled = false });
        return menu;
    }

    /// <summary>系統匣的「活動範圍（全部）」。</summary>
    private ToolStripMenuItem AreaMenuAll()
    {
        var menu = new ToolStripMenuItem("活動範圍（全部）");
        menu.DropDownItems.Add(Item("都待在螢幕左側", () => SetAreaForAll(AreaPreset.Left)));
        menu.DropDownItems.Add(Item("都待在螢幕右側", () => SetAreaForAll(AreaPreset.Right)));
        menu.DropDownItems.Add(Item("都不限範圍", () => SetAreaForAll(null)));
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(new ToolStripMenuItem("個別設定：在寵物身上按右鍵 →「活動範圍」") { Enabled = false });
        return menu;
    }
}

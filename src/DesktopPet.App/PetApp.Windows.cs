using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App;

/// <summary>
/// 和資料夾視窗互動：視窗移動時站在上面的寵物跟著走、把寵物拖進資料夾視窗住下來、
/// 住在資料夾裡的寵物只在那個資料夾開著時出現，而且待在那個視窗的圖層（不是置頂）。
/// </summary>
internal sealed partial class PetApp
{
    private readonly HashSet<IntPtr> _petHandles = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private HintBubble? _hint;
    private string? _hintText;
    private double _lastHintCheck;
    private IntPtr _lastForeground;
    private double _rescanWindowsAt = -1;

    /// <summary>每一格：讀取資料夾視窗現在的位置（使用者拖著視窗時，站在上面的寵物跟著移動）。</summary>
    private void PollWindows(double now)
    {
        if (!_settings.WindowsArePlatforms) return;
        bool changed = false;
        foreach (var w in _world.Windows)
        {
            var hwnd = (IntPtr)w.Handle;
            bool visible = IsShowing(hwnd);
            var frame = w.Frame;
            if (visible && Native.TryGetVisibleRect(hwnd, out var r)) frame = new RectD(r.Left, r.Top, r.Right, r.Bottom);
            changed |= _world.UpdateWindow(w.Handle, frame, visible);
        }
        // 視窗停下來之後重新掃一次（哪些邊被其他視窗擋住可能變了）
        if (changed) _rescanWindowsAt = now + 0.3;
        else if (_rescanWindowsAt > 0 && now >= _rescanWindowsAt)
        {
            _rescanWindowsAt = -1;
            _scanner.Poke();
        }
        // 換了前景視窗（開了新的資料夾、點了別的視窗）：馬上重新掃描
        var fg = Native.GetForegroundWindow();
        if (fg != _lastForeground)
        {
            _lastForeground = fg;
            _scanner.Poke();
        }
    }

    /// <summary>視窗開著、沒有最小化、在目前的虛擬桌面上。</summary>
    private static bool IsShowing(IntPtr hwnd)
        => Native.IsWindow(hwnd) && Native.IsWindowVisible(hwnd) && !Native.IsIconic(hwnd) && !Native.IsCloaked(hwnd);

    /// <summary>掃描結果裡的資料夾視窗（位置用現在的，掃描時的可能已經過時）。</summary>
    private void ApplyWindows(DesktopSnapshot snap)
    {
        if (!_settings.WindowsArePlatforms)
        {
            if (_world.Windows.Count > 0) _world.SetWindows(Array.Empty<WindowSurface>());
            _addedWork.Clear();
            return;
        }
        // 讀取失敗（例如檔案總管正在重新啟動）：保留上一次的
        if (!snap.WindowsAvailable) return;
        var list = new List<WindowSurface>(snap.Windows);
        // 寵物在上面工作的視窗（終端機、瀏覽器）：還需要的才放
        foreach (var w in snap.WorkWindows)
            if (_workHandles.Contains(w.Handle) && !list.Any(x => x.Handle == w.Handle)) list.Add(w);
        // 這次剛好沒讀到、但其實還開著的資料夾視窗：先留著（不然住在裡面的寵物會閃一下）
        foreach (var old in _world.Windows)
        {
            var hwnd = (IntPtr)old.Handle;
            if (list.Any(w => w.Handle == old.Handle)) { old.MissedScans = 0; continue; }
            // 剛加進來、掃描執行緒還沒讀到的工作視窗
            if (_workHandles.Contains(old.Handle) && IsShowing(hwnd)) { list.Add(old); continue; }
            if (!IsShowing(hwnd) || Native.ClassNameOf(hwnd) != "CabinetWClass" || ++old.MissedScans > 3) continue;
            list.Add(old);
        }
        foreach (var w in list)
        {
            var hwnd = (IntPtr)w.Handle;
            // 掃描時的位置、狀態可能已經過時：用現在的
            w.Visible = IsShowing(hwnd);
            if (w.Visible && Native.TryGetVisibleRect(hwnd, out var r))
                w.SetFrame(new RectD(r.Left, r.Top, r.Right, r.Bottom));
        }
        _world.SetWindows(list);
    }

    public void SetWindowsArePlatforms(bool on)
    {
        _settings.WindowsArePlatforms = on;
        _world.WindowsArePlatforms = on;
        _scanner.ReadWindows = on;
        if (on) _scanner.Poke();
        else
        {
            _world.SetWindows(Array.Empty<WindowSurface>());
            _addedWork.Clear();
            if (_pets.Any(h => h.Pet.IsResident))
                ShowBalloon("住在資料夾裡的寵物先躲起來了", "重新打開「和資料夾視窗互動」之後，打開牠們的資料夾就會再出現。");
        }
        UpdateTrayChecks();
        _settings.Save();
    }

    // ───────── 住在資料夾裡的寵物 ─────────

    /// <summary>
    /// 讓你看到這隻寵物。住在資料夾裡的：家開著就把家拉到前面；家沒開（牠躲在裡面）就打開那個資料夾，
    /// 牠會出現在家裡。在桌面上的：到最上層待一下、開心一下。
    /// </summary>
    private void ShowPet(PetHost h)
    {
        var pet = h.Pet;
        if (pet.IsResident && h.Entry.Home is { Length: > 0 } home)
        {
            // 資料夾視窗還在（最小化了、在別的桌面）：叫回來；已經關掉了：重新打開
            if (_world.FindFolderWindow(pet.HomeKey) is { } w && Native.IsWindow((IntPtr)w.Handle))
            {
                var hwnd = (IntPtr)w.Handle;
                if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
                Native.SetForegroundWindow(hwnd);
            }
            else OpenPath(home);
            _scanner.Poke();
            return;
        }
        if (h.Away) return;
        h.FrontUntil = _clock.Elapsed.TotalSeconds + 10;
        pet.React("here", "sparkle", "happy");
    }

    /// <summary>家不見多久才回去（秒）。</summary>
    private const double HomeGoneGrace = 0.6;

    /// <summary>
    /// 住在資料夾裡的寵物：家開著才出現（家剛打開時直接出現在家裡）。
    /// 家沒開著、但牠在叫你（牠負責的流程完成、失敗、要你確認）：出來桌面上叫你，你看過之後再回去。
    /// 回傳 false = 這一格不用更新、不用畫。
    /// </summary>
    private bool UpdatePresence(PetHost h, double now)
    {
        var pet = h.Pet;
        bool gone = pet.IsResident && pet.HomeWindow == null && !h.IsDragging && !WantsYou(h);
        if (!gone) h.HomeGoneAt = double.NaN;
        else if (double.IsNaN(h.HomeGoneAt)) h.HomeGoneAt = now;
        // 家只是閃一下不見（掃描漏掉一次、切換分頁、從最小化還原）：等一下再走，
        // 不然回家的動畫每一格都重新開始，寵物看起來就像停格了
        bool homeward = gone && (h.Away || now - h.HomeGoneAt >= HomeGoneGrace);
        // 看得到的寵物要回家：先播回家的動畫（開心一下、「啵」一聲消失），播完才藏起來
        bool away = homeward && (h.Away || !_shown || pet.LeftForHome);
        if (homeward && !away) pet.LeaveForHome();
        else if (!homeward && pet.LeavingForHome) pet.Brain.Interrupt(pet); // 又有事要叫你：不回去了
        if (away == h.Away) return !away;
        h.Away = away;
        if (away)
        {
            h.Window.Hide();
            return false;
        }
        // 家開著：出現在家裡；家沒開著（出來叫你）：從原本的位置掉到桌面上
        if (pet.IsResident && !pet.ArriveHome()) DropAt(h, pet.Pos);
        if (_shown) h.Window.Show();
        return true;
    }

    /// <summary>
    /// 寵物在哪一層（每一格）：緊貼在 <see cref="LayerOf"/> 那個視窗的上面，或是最上層。
    /// 平常待在桌面這一層，你在用的視窗都在牠前面，所以不會擋到你；有狀況時才到最上層。
    /// </summary>
    private void KeepZOrder(PetHost h, double now)
    {
        if (!h.Window.IsHandleCreated) return;
        var below = LayerOf(h, now);
        if (below == IntPtr.Zero)
        {
            if (!h.Topmost)
            {
                h.Topmost = true;
                h.Window.BringToTopmost();
            }
            return;
        }
        h.Topmost = false;
        if (now - h.ZFixedAt < 0.05) return; // 最多每秒調整 20 次
        h.ZFixedAt = now;
        ZOrder.KeepAbove(h.Window.Handle, below, _petHandles);
    }

    /// <summary>
    /// 寵物要緊貼在哪個視窗上面（IntPtr.Zero = 最上層）：
    /// <list type="bullet">
    /// <item>被拖著、剛丟出去（還在飛）：最上層。</item>
    /// <item>在叫你（需要你、完成、失敗，你還沒看）、「叫過來」之後一陣子：最上層。</item>
    /// <item>住在資料夾裡：家（資料夾視窗）。</item>
    /// <item>站在工作的視窗上：那個視窗（被別的視窗蓋住時一起被蓋住）。</item>
    /// <item>其他：桌面。</item>
    /// </list>
    /// 設定「寵物永遠在最上層」時照舊：住在資料夾裡的緊貼在家上面，其他都在最上層。
    /// </summary>
    private IntPtr LayerOf(PetHost h, double now)
    {
        var pet = h.Pet;
        if (h.IsDragging)
        {
            h.FrontUntil = now + 2;
            return IntPtr.Zero;
        }
        bool onTop = _settings.AlwaysOnTop;
        if (!onTop && (now < h.FrontUntil || WantsYou(h))) return IntPtr.Zero;
        if (pet.IsResident) return pet.HomeWindow is { } home ? (IntPtr)home.Handle : IntPtr.Zero;
        if (onTop) return IntPtr.Zero;
        if (pet.WorkPlace is { } work && pet.AtStation()) return (IntPtr)work.Handle;
        return DesktopHost(now);
    }

    /// <summary>寵物在叫你：牠的工作需要你、完成或失敗了，你還沒看。</summary>
    private bool WantsYou(PetHost h) => h.Pet.Calling || _jobs.JobOf(h.WorkerKey) is { Pending: true };

    private IntPtr _desktopHost;
    private double _desktopHostAt = double.NegativeInfinity;

    /// <summary>桌面的視窗（每 5 秒確認一次；Explorer 重新啟動時會換）。找不到時寵物留在最上層。</summary>
    private IntPtr DesktopHost(double now)
    {
        if (now - _desktopHostAt > 5 || _desktopHost != IntPtr.Zero && !Native.IsWindow(_desktopHost))
        {
            _desktopHostAt = now;
            var found = ZOrder.DesktopHost();
            if (found != _desktopHost)
                Log.Info(found == IntPtr.Zero ? "找不到桌面的視窗：寵物留在最上層" : $"桌面的視窗：{Native.ClassNameOf(found)}");
            _desktopHost = found;
        }
        return _desktopHost;
    }

    /// <summary>寵物自己這一層的視窗（寵物、頭上的對話框）：調整前後順序時彼此不用讓來讓去。</summary>
    private void RefreshPetHandles()
    {
        _petHandles.Clear();
        foreach (var h in _pets)
            if (h.Window.IsHandleCreated) _petHandles.Add(h.Window.Handle);
        foreach (var b in _bubbles.Values)
            if (b.IsHandleCreated) _petHandles.Add(b.Handle);
        // 桌面上的便利貼也在這一層：和寵物疊在一起時彼此不用讓來讓去
        foreach (var s in _stickies.Values)
            if (s.IsHandleCreated) _petHandles.Add(s.Handle);
    }

    /// <summary>住進某個資料夾視窗顯示的資料夾。</summary>
    private void MoveIn(PetHost host, WindowSurface win, double? nearX = null)
    {
        if (win.FolderPath == null) return;
        bool already = host.Pet.HomeKey == win.FolderKey;
        host.Entry.Home = win.FolderPath;
        host.Pet.MoveInto(win.FolderKey, nearX ?? win.Frame.CenterX);
        if (host.Away)
        {
            host.Away = false;
            if (_shown) host.Window.Show();
        }
        _settings.Save();
        RebuildPetMenus();
        Log.Info($"{host.Pet.Def.Name} 住進 {win.FolderPath}");
        if (!already)
            ShowBalloon($"{host.Pet.Def.Name}住進了「{win.Title}」",
                "以後只有打開這個資料夾時才會出現。\n右鍵點牠：在這個資料夾裡找檔案，或搬回桌面。");
    }

    /// <summary>搬回桌面（變回一般的桌面寵物）。</summary>
    private void MoveOut(PetHost host)
    {
        if (!host.Pet.IsResident) return;
        string name = FolderName(host.Entry.Home);
        host.Entry.Home = null;
        host.Pet.MoveInto(null);
        if (host.Away)
        {
            host.Away = false;
            if (_shown) host.Window.Show();
            DropAt(host, CursorPos());
        }
        _settings.Save();
        RebuildPetMenus();
        host.Pet.React("moved_out", "heart", "happy");
        ShowBalloon($"{host.Pet.Def.Name}搬回桌面了", $"離開了「{name}」，又可以在整個桌面上跑來跑去。");
    }

    /// <summary>資料夾的名稱：開著的話用視窗上顯示的名稱（例如「文件」），否則用路徑最後一段。</summary>
    private string FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var key = WindowSurface.KeyOf(path);
        if (_world.FindFolderWindow(key) is { } w && w.FolderKey == key && !string.IsNullOrWhiteSpace(w.Title)) return w.Title;
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    // ───────── 把寵物拖進資料夾視窗 ─────────

    /// <summary>滑鼠下面（略過自己的寵物）是哪個資料夾視窗；要在視窗「裡面」，頂邊不算。</summary>
    private WindowSurface? FolderWindowAt(Vec2 p)
    {
        if (!_settings.WindowsArePlatforms || _world.Windows.Count == 0) return null;
        var hwnd = ZOrder.TopWindowAt((int)p.X, (int)p.Y, _ownPid);
        if (hwnd == IntPtr.Zero) return null;
        var w = _world.FindWindow(hwnd.ToInt64());
        if (w == null || !w.Visible || p.Y < w.Frame.Top + 8) return null;
        if (_addedWork.Contains(w.Handle)) return null; // 寵物在上面工作的終端機、瀏覽器：不是資料夾
        return w;
    }

    /// <summary>放開拖著的寵物：輕輕放進資料夾視窗裡 = 住進去。用丟的照常飛出去。</summary>
    private bool OnPetReleased(PetHost host, Vec2 velocity)
    {
        HideHint();
        if (velocity.Length > 700 * PrimaryDpiScale()) return false;
        var win = FolderWindowAt(CursorPos());
        if (win?.FolderPath == null) return false;
        MoveIn(host, win, CursorPos().X);
        return true;
    }

    /// <summary>拖著寵物經過資料夾視窗時，在滑鼠旁邊提示放開會怎樣。</summary>
    private void UpdateDragHint(double now)
    {
        PetHost? dragging = null;
        foreach (var h in _pets) if (h.IsDragging) { dragging = h; break; }
        if (dragging == null || !_settings.WindowsArePlatforms)
        {
            HideHint();
            return;
        }
        if (now - _lastHintCheck >= 0.1)
        {
            _lastHintCheck = now;
            var w = FolderWindowAt(CursorPos());
            _hintText = w == null ? null
                : w.FolderPath == null ? $"「{w.Title}」不是一般的資料夾，不能住在這裡"
                : dragging.Pet.HomeKey == w.FolderKey ? $"放開：回到「{w.Title}」"
                : $"放開：住進「{w.Title}」";
        }
        if (_hintText == null)
        {
            HideHint();
            return;
        }
        _hint ??= new HintBubble();
        _hint.ShowAt(_hintText, Control.MousePosition);
    }

    private void HideHint()
    {
        _hintText = null;
        _hint?.ShowAt(null, Point.Empty);
    }

    private IEnumerable<string> WindowDebugLines()
    {
        if (!_settings.WindowsArePlatforms)
        {
            yield return "資料夾視窗互動：關";
            yield break;
        }
        var s = _lastSnapshot;
        yield return $"資料夾視窗 {_world.Windows.Count - _addedWork.Count}　工作視窗 {_addedWork.Count}　可爬的邊 {_world.Walls.Count}"
            + (s?.WindowError != null ? "　讀取錯誤：" + s.WindowError : "");
        foreach (var w in _world.Windows.Take(5))
        {
            var f = w.Frame;
            int tops = _world.Platforms.Count(p => p.Window == w);
            yield return $"  「{w.Title}」{w.FolderPath ?? (_addedWork.Contains(w.Handle) ? "（工作視窗）" : "（虛擬資料夾）")}  {f.Left:0},{f.Top:0} {f.Width:0}x{f.Height:0}"
                + $"{(w.Visible ? "" : " 隱藏")}  頂邊 {tops} 段  牆 {_world.Walls.Count(x => x.Window == w)}";
        }
        foreach (var h in _pets.Where(h => h.Pet.IsResident))
            yield return $"  {h.Pet.Def.Name} 住在 {h.Entry.Home}{(h.Away ? "（資料夾沒開，躲起來了）" : h.Pet.AtHome() ? "" : "（出去玩）")}";
        foreach (var line in WorkWindowDebugLines()) yield return line;
    }
}

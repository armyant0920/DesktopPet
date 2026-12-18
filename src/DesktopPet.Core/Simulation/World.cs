namespace DesktopPet.Core.Simulation;

public enum PlatformKind { Floor, Icon, Window }

/// <summary>可以站上去的水平面（單向平台：只能從上方落下站上去）。座標為螢幕實體像素。</summary>
public sealed class Platform
{
    public double Left;
    public double Right;
    public double Top;
    public PlatformKind Kind;
    public DesktopIcon? Icon;
    /// <summary>視窗頂邊的平台：屬於哪個視窗（視窗移動時站在上面的寵物會跟著動）。</summary>
    public WindowSurface? Window;

    public double Width => Right - Left;
    public double CenterX => (Left + Right) * 0.5;
    public bool CoversX(double x) => x >= Left && x <= Right;
    public override string ToString() => $"{Kind} [{Left:0}..{Right:0}] @ {Top:0}";
}

/// <summary>桌面圖示資訊（由平台層提供）。</summary>
public sealed class DesktopIcon
{
    public string Name { get; init; } = "";
    public string? Path { get; init; }
    /// <summary>整個項目（圖示 + 文字）的範圍。</summary>
    public RectD ItemRect { get; init; }
    /// <summary>圖示圖片本身的範圍。</summary>
    public RectD ImageRect { get; init; }
    /// <summary>是否被視窗擋住（擋住時不當平台）。</summary>
    public bool Covered { get; set; }
}

/// <summary>
/// 可以攀爬的垂直面（視窗的左右兩側）。寵物貼在牆的外側：
/// <see cref="Side"/> = -1 表示寵物在牆的左邊（視窗左緣），+1 表示在右邊（視窗右緣）。
/// </summary>
public sealed class Wall
{
    public double X;
    public double Top;
    public double Bottom;
    public int Side;
    public WindowSurface? Window;

    public bool CoversY(double y) => y >= Top && y <= Bottom;
    public override string ToString() => $"Wall x={X:0} [{Top:0}..{Bottom:0}] side={Side}";
}

/// <summary>
/// 桌面上開著的視窗（目前是檔案總管的資料夾視窗），由平台層提供。
/// 頂邊是可以站的平台，左右兩側是可以爬的牆。座標為螢幕實體像素。
/// </summary>
public sealed class WindowSurface
{
    public long Handle { get; init; }
    public string Title { get; set; } = "";
    /// <summary>顯示中的資料夾路徑（「本機」之類的虛擬資料夾 = null）。</summary>
    public string? FolderPath { get; set; }
    /// <summary>看得到的視窗外框。</summary>
    public RectD Frame { get; private set; }
    public bool Visible { get; set; } = true;
    /// <summary>頂邊沒被其他視窗擋住的區段（相對於 Frame.Left）；null = 全部露出。</summary>
    public IReadOnlyList<(double From, double To)>? TopExposed { get; set; }
    /// <summary>左、右兩側沒被擋住的區段（相對於 Frame.Top）；null = 全部露出。</summary>
    public IReadOnlyList<(double From, double To)>? LeftExposed { get; set; }
    public IReadOnlyList<(double From, double To)>? RightExposed { get; set; }

    /// <summary>連續幾次掃描沒讀到（給 Windows 程式用：偶爾讀取失敗時先保留）。</summary>
    public int MissedScans { get; set; }

    /// <summary>四個邊累計移動了多少（寵物用來跟著視窗移動）。</summary>
    public double ShiftLeft { get; private set; }
    public double ShiftTop { get; private set; }
    public double ShiftRight { get; private set; }
    public double ShiftBottom { get; private set; }

    public WindowSurface(long handle, RectD frame)
    {
        Handle = handle;
        Frame = frame;
    }

    /// <summary>資料夾路徑的比較用字串（不分大小寫、去掉結尾斜線）。</summary>
    public string? FolderKey => KeyOf(FolderPath);

    public static string? KeyOf(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : path.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();

    /// <summary>更新外框；回傳是否有變。</summary>
    public bool SetFrame(RectD frame)
    {
        if (frame == Frame) return false;
        ShiftLeft += frame.Left - Frame.Left;
        ShiftTop += frame.Top - Frame.Top;
        ShiftRight += frame.Right - Frame.Right;
        ShiftBottom += frame.Bottom - Frame.Bottom;
        Frame = frame;
        return true;
    }

    public override string ToString() => $"「{Title}」{Frame}{(Visible ? "" : " 隱藏")}";
}

/// <summary>螢幕資訊。</summary>
public sealed record ScreenArea(RectD Bounds, RectD WorkArea);

/// <summary>寵物所在的世界：螢幕、地板、桌面圖示、滑鼠位置。</summary>
public sealed class World
{
    public RectD Bounds { get; private set; }
    public IReadOnlyList<ScreenArea> Screens { get; private set; } = Array.Empty<ScreenArea>();
    public IReadOnlyList<DesktopIcon> Icons { get; private set; } = Array.Empty<DesktopIcon>();
    public bool IconsArePlatforms { get; set; } = true;
    /// <summary>資料夾視窗的頂邊可以站、兩側可以爬。</summary>
    public bool WindowsArePlatforms { get; set; } = true;
    public IReadOnlyList<WindowSurface> Windows => _windows;

    public Vec2 Cursor { get; set; }
    public bool CursorKnown { get; set; }
    public bool MouseButtonDown { get; set; }

    /// <summary>
    /// 使用者正在打字的地方（null = 沒有在打字）。擋到的寵物會變淡、讓滑鼠穿透，然後走開；
    /// 其他寵物不會走進來。由 <see cref="TypingTracker"/> 算出。
    /// </summary>
    public RectD? KeepClear { get; set; }
    /// <summary>擋到打字的寵物變淡到多少（0～1）。</summary>
    public double KeepClearOpacity { get; set; } = 0.3;

    private readonly List<Pet> _pets = new();
    /// <summary>
    /// 現在在這個世界裡的寵物（互相保持距離、撞到有反應）。由執行模擬的一方設定：
    /// App 只放看得到的寵物（住在資料夾裡、資料夾沒開著的不算）。
    /// </summary>
    public IReadOnlyList<Pet> Pets => _pets;

    public void SetPets(IEnumerable<Pet> pets)
    {
        _pets.Clear();
        foreach (var p in pets) if (p.World == this && !_pets.Contains(p)) _pets.Add(p);
    }

    private readonly List<Platform> _platforms = new();
    private readonly List<RectD> _obstacles = new();
    private readonly List<WindowSurface> _windows = new();
    private readonly List<Wall> _walls = new();
    public IReadOnlyList<Platform> Platforms => _platforms;
    public IReadOnlyList<Wall> Walls => _walls;
    public IReadOnlyList<RectD> Obstacles => _obstacles;
    /// <summary>每次平台重建時 +1（行為可以據此判斷資料是否更新）。</summary>
    public int Version { get; private set; }

    /// <summary>合併相鄰圖示平台時允許的最大間隙（像素）。</summary>
    public double IconMergeGap { get; set; } = 40;

    public World(IEnumerable<ScreenArea> screens)
    {
        SetScreens(screens);
    }

    public static World SingleScreen(double width, double height, double taskbar = 40)
        => new(new[] { new ScreenArea(new RectD(0, 0, width, height), new RectD(0, 0, width, height - taskbar)) });

    public void SetScreens(IEnumerable<ScreenArea> screens)
    {
        Screens = screens.ToList();
        var b = new RectD(0, 0, 0, 0);
        foreach (var s in Screens) b = b.Union(s.Bounds);
        Bounds = b.IsEmpty ? new RectD(0, 0, 1920, 1080) : b;
        Rebuild();
    }

    public void SetIcons(IEnumerable<DesktopIcon> icons)
    {
        Icons = icons.ToList();
        Rebuild();
    }

    /// <summary>
    /// 換成新的視窗清單。同一個 Handle 的視窗沿用原本的物件（站在上面的寵物才跟得上），
    /// 位置改變視為移動。
    /// </summary>
    public void SetWindows(IEnumerable<WindowSurface> windows)
    {
        var incoming = windows.ToList();
        var old = _windows.ToDictionary(w => w.Handle);
        _windows.Clear();
        foreach (var w in incoming)
        {
            if (old.TryGetValue(w.Handle, out var cur))
            {
                cur.SetFrame(w.Frame);
                cur.Title = w.Title;
                cur.FolderPath = w.FolderPath;
                cur.Visible = w.Visible;
                cur.TopExposed = w.TopExposed;
                cur.LeftExposed = w.LeftExposed;
                cur.RightExposed = w.RightExposed;
                _windows.Add(cur);
            }
            else _windows.Add(w);
        }
        Rebuild();
    }

    /// <summary>視窗移動、縮放、最小化（每一格都可以呼叫；沒變就不做事）。</summary>
    public bool UpdateWindow(long handle, RectD frame, bool visible)
    {
        var w = FindWindow(handle);
        if (w == null) return false;
        bool changed = w.SetFrame(frame);
        if (w.Visible != visible) { w.Visible = visible; changed = true; }
        if (changed) Rebuild();
        return changed;
    }

    public WindowSurface? FindWindow(long handle)
    {
        foreach (var w in _windows) if (w.Handle == handle) return w;
        return null;
    }

    /// <summary>
    /// 正在顯示某個資料夾（或它裡面的子資料夾）的視窗。
    /// 優先順序：看得到、剛好是這個資料夾 → 看得到的子資料夾 → 看不到的。
    /// </summary>
    public WindowSurface? FindFolderWindow(string? folderKey)
    {
        if (folderKey == null) return null;
        WindowSurface? best = null;
        int bestRank = int.MaxValue;
        foreach (var w in _windows)
        {
            var key = w.FolderKey;
            if (key == null) continue;
            bool exact = key == folderKey;
            if (!exact && !IsInside(key, folderKey)) continue;
            int rank = (w.Visible ? 0 : 2) + (exact ? 0 : 1);
            if (rank < bestRank) { best = w; bestRank = rank; }
        }
        return best;
    }

    /// <summary>key 是不是 folderKey 裡面的子資料夾（兩個都是 <see cref="WindowSurface.KeyOf"/> 的格式）。</summary>
    private static bool IsInside(string key, string folderKey)
        => key.Length > folderKey.Length && key.StartsWith(folderKey, StringComparison.Ordinal)
            && (key[folderKey.Length] == '\\' || folderKey.EndsWith(':'));

    /// <summary>視窗頂邊離螢幕上緣至少要有這麼多空間，寵物站上去才看得到（最大化的視窗不能站）。</summary>
    public double MinWindowTopRoom { get; set; } = 48;

    public void Rebuild()
    {
        _platforms.Clear();
        _obstacles.Clear();
        _walls.Clear();
        foreach (var s in Screens)
        {
            // 工作區是空的（例如剛從待機醒來時 Windows 暫時回報 0 大小）就用整個螢幕；連螢幕都是空的就不建地板
            var area = s.WorkArea.IsEmpty ? s.Bounds : s.WorkArea;
            if (area.IsEmpty) continue;
            _platforms.Add(new Platform { Left = area.Left, Right = area.Right, Top = area.Bottom, Kind = PlatformKind.Floor });
        }

        if (IconsArePlatforms)
        {
            var visible = Icons.Where(i => !i.Covered && !i.ImageRect.IsEmpty)
                .OrderBy(i => i.ImageRect.Top).ThenBy(i => i.ImageRect.Left).ToList();
            Platform? cur = null;
            foreach (var icon in visible)
            {
                var r = icon.ImageRect;
                double left = r.Left + r.Width * 0.08, right = r.Right - r.Width * 0.08;
                if (cur != null && Math.Abs(cur.Top - r.Top) < 2 && left - cur.Right < IconMergeGap && left >= cur.Left)
                {
                    cur.Right = Math.Max(cur.Right, right); // 同一排相鄰的圖示合併成一條可以走的平台
                }
                else
                {
                    cur = new Platform { Left = left, Right = right, Top = r.Top, Kind = PlatformKind.Icon, Icon = icon };
                    _platforms.Add(cur);
                }
                _obstacles.Add(r);
            }
        }

        if (WindowsArePlatforms)
            foreach (var w in _windows)
                if (w.Visible) AddWindowSurfaces(w);
        Version++;
    }

    private void AddWindowSurfaces(WindowSurface w)
    {
        var f = w.Frame;
        if (f.IsEmpty || f.Width < 60 || f.Height < 40) return;
        var screen = ScreenAt(f.CenterX, f.Top) ?? ScreenAt(f.CenterX, f.CenterY);
        if (screen == null) return;
        var work = screen.WorkArea;

        // 頂邊（扣掉被擋住的部分）
        if (f.Top - screen.Bounds.Top >= MinWindowTopRoom && f.Top < work.Bottom - 8)
        {
            foreach (var (a, b) in w.TopExposed ?? new[] { (0.0, f.Width) })
            {
                double left = Math.Max(f.Left + a, work.Left), right = Math.Min(f.Left + b, work.Right);
                if (right - left >= 12) _platforms.Add(new Platform { Left = left, Right = right, Top = f.Top, Kind = PlatformKind.Window, Window = w });
            }
        }

        // 左右兩側（外面要有空間才爬得上去；最大化或貼齊螢幕邊緣的就不行）
        double bottom = Math.Min(f.Bottom, work.Bottom);
        if (f.Left - work.Left >= 24)
            AddWalls(w, f.Left, -1, w.LeftExposed, f.Top, bottom);
        if (work.Right - f.Right >= 24)
            AddWalls(w, f.Right, 1, w.RightExposed, f.Top, bottom);
    }

    private void AddWalls(WindowSurface w, double x, int side, IReadOnlyList<(double From, double To)>? exposed, double top, double bottom)
    {
        foreach (var (a, b) in exposed ?? new[] { (0.0, bottom - top) })
        {
            double t = Math.Max(top, top + a), btm = Math.Min(bottom, top + b);
            if (btm - t >= 24) _walls.Add(new Wall { X = x, Top = t, Bottom = btm, Side = side, Window = w });
        }
    }

    public ScreenArea? ScreenAt(double x, double y)
    {
        foreach (var s in Screens) if (s.Bounds.Contains(x, y)) return s;
        return null;
    }

    /// <summary>某個視窗某一側、涵蓋高度 y 的牆（找不到就回傳離 y 最近的那段）。</summary>
    public Wall? FindWall(WindowSurface? window, int side, double y)
    {
        Wall? best = null;
        double bestD = double.MaxValue;
        foreach (var wall in _walls)
        {
            if (wall.Window != window || wall.Side != side) continue;
            double d = wall.CoversY(y) ? 0 : Math.Min(Math.Abs(wall.Top - y), Math.Abs(wall.Bottom - y));
            if (d < bestD) { bestD = d; best = wall; }
        }
        return best;
    }

    /// <summary>某個視窗的頂邊、涵蓋 x 的平台。</summary>
    public Platform? WindowTop(WindowSurface window, double x)
    {
        foreach (var p in _platforms)
            if (p.Window == window && p.CoversX(x)) return p;
        return null;
    }

    /// <summary>腳底 (x, y) 是否踩在某個平台上。</summary>
    public Platform? FindSupport(double x, double y, double tolerance)
    {
        Platform? best = null;
        foreach (var p in _platforms)
        {
            if (!p.CoversX(x)) continue;
            if (Math.Abs(p.Top - y) <= tolerance && (best == null || p.Top < best.Top)) best = p;
        }
        return best;
    }

    /// <summary>從 prevY 往下移動到 newY 的途中，第一個穿過的平台。</summary>
    public Platform? FindLanding(double x, double prevY, double newY)
    {
        Platform? best = null;
        foreach (var p in _platforms)
        {
            if (!p.CoversX(x)) continue;
            if (p.Top >= prevY - 0.01 && p.Top <= newY && (best == null || p.Top < best.Top)) best = p;
        }
        return best;
    }

    /// <summary>x 位置正下方（y 以下）最近的平台。</summary>
    public Platform? PlatformBelow(double x, double y)
    {
        Platform? best = null;
        foreach (var p in _platforms)
            if (p.CoversX(x) && p.Top >= y - 0.5 && (best == null || p.Top < best.Top)) best = p;
        return best;
    }

    /// <summary>某點所在螢幕的地板。</summary>
    public Platform NearestFloor(double x)
    {
        Platform? best = null;
        double bestD = double.MaxValue;
        foreach (var p in _platforms)
        {
            if (p.Kind != PlatformKind.Floor) continue;
            double d = p.CoversX(x) ? 0 : Math.Min(Math.Abs(p.Left - x), Math.Abs(p.Right - x));
            if (d < bestD) { bestD = d; best = p; }
        }
        return best ?? new Platform { Left = Bounds.Left, Right = Bounds.Right, Top = Bounds.Bottom, Kind = PlatformKind.Floor };
    }
}

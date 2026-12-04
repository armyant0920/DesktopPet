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

/// <summary>螢幕資訊。</summary>
public sealed record ScreenArea(RectD Bounds, RectD WorkArea);

/// <summary>寵物所在的世界：螢幕、地板、桌面圖示、滑鼠位置。</summary>
public sealed class World
{
    public RectD Bounds { get; private set; }
    public IReadOnlyList<ScreenArea> Screens { get; private set; } = Array.Empty<ScreenArea>();
    public IReadOnlyList<DesktopIcon> Icons { get; private set; } = Array.Empty<DesktopIcon>();
    public bool IconsArePlatforms { get; set; } = true;

    public Vec2 Cursor { get; set; }
    public bool CursorKnown { get; set; }
    public bool MouseButtonDown { get; set; }

    private readonly List<Platform> _platforms = new();
    private readonly List<RectD> _obstacles = new();
    public IReadOnlyList<Platform> Platforms => _platforms;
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

    public void Rebuild()
    {
        _platforms.Clear();
        _obstacles.Clear();
        foreach (var s in Screens)
            _platforms.Add(new Platform { Left = s.WorkArea.Left, Right = s.WorkArea.Right, Top = s.WorkArea.Bottom, Kind = PlatformKind.Floor });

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
        Version++;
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

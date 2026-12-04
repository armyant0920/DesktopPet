namespace DesktopPet.Core.Simulation;

/// <summary>
/// 打字時讓路：記住「使用者正在打字的地方」，停手幾秒後自動解除。
/// 程式只會告訴它「剛剛有打字、在哪裡」，從來不知道按了哪些鍵。
/// </summary>
public sealed class TypingTracker
{
    /// <summary>停止打字後，還要維持幾秒（打字中短暫停頓時，寵物不會馬上走回來）。</summary>
    public double Linger { get; set; } = 4;
    /// <summary>連續打字時，範圍最多合併到多大（像素；超過就換成新的位置）。</summary>
    public double MaxWidth { get; set; } = 900;
    public double MaxHeight { get; set; } = 260;

    /// <summary>目前要讓開的範圍（null = 沒有在打字）。</summary>
    public RectD? Zone { get; private set; }
    /// <summary>範圍是怎麼找到的（除錯圖層顯示用，例如「文字插入點」）。</summary>
    public string? Source { get; private set; }
    public bool Active => Zone != null;
    /// <summary>還剩幾秒解除。</summary>
    public double Remaining { get; private set; }

    /// <summary>
    /// 剛剛有打字，位置在 zone。和上一個範圍重疊或很近時合併（一邊打字插入點一邊往右移，
    /// 範圍會涵蓋整行，寵物不會被一點一點地往旁邊推）。
    /// </summary>
    public void Typed(RectD zone, string source)
    {
        if (zone.IsEmpty) return;
        if (Zone is { } old && old.Inflate(60, 30).Intersects(zone))
        {
            var u = old.Union(zone);
            Zone = u.Width <= MaxWidth && u.Height <= MaxHeight ? u : zone;
        }
        else Zone = zone;
        Source = source;
        Remaining = Linger;
    }

    public void Update(double dt)
    {
        if (Zone == null) return;
        Remaining -= dt;
        if (Remaining <= 0) Clear();
    }

    public void Clear()
    {
        Zone = null;
        Source = null;
        Remaining = 0;
    }
}

/// <summary>從「打字的位置」算出寵物要讓開的範圍（純計算，方便測試）。</summary>
public static class TypingZone
{
    /// <summary>
    /// 文字插入點（游標閃爍的那條線）周圍。字會往右邊長，所以右邊留比較多；
    /// 上面留一點給剛打完的上一行。dpi = 螢幕縮放（1 = 100%）。
    /// </summary>
    public static RectD AroundCaret(RectD caret, double dpi = 1)
    {
        double h = Math.Max(caret.Height, 12 * dpi);
        return new RectD(caret.Left - 120 * dpi, caret.Top - 30 * dpi - h * 0.5, caret.Right + 240 * dpi, caret.Top + h + 24 * dpi);
    }

    /// <summary>
    /// 正在輸入的欄位（搜尋框、聊天輸入框…）周圍。欄位太大（整個編輯器、整個瀏覽器）時回傳 null：
    /// 那樣等於整個視窗都不能待，改用插入點或滑鼠位置。
    /// </summary>
    public static RectD? AroundField(RectD field, RectD screen, double dpi = 1)
    {
        if (field.IsEmpty || screen.IsEmpty) return null;
        if (field.Width > screen.Width * 0.6 || field.Height > Math.Max(160 * dpi, screen.Height * 0.25)) return null;
        return field.Inflate(16 * dpi, 16 * dpi);
    }

    /// <summary>不知道插入點時，用一個點（最後點擊的位置、滑鼠）猜：大致是一行字的大小。</summary>
    public static RectD AroundPoint(Vec2 p, double dpi = 1)
        => new(p.X - 140 * dpi, p.Y - 40 * dpi, p.X + 240 * dpi, p.Y + 32 * dpi);

    /// <summary>
    /// 綜合手上的線索算出要讓開的範圍，依可靠程度：
    /// 文字插入點（有輸入欄位的話不超出欄位太多）→ 輸入欄位（夠小的話）→ 一個點（最後點擊、滑鼠）。
    /// 什麼都沒有 = null。Source 是給除錯圖層看的說明。
    /// </summary>
    public static (RectD Zone, string Source)? From(RectD? caret, RectD? field, Vec2? point, RectD screen, double dpi = 1)
    {
        var box = field is { } f ? AroundField(f, screen, dpi) : null;
        if (caret is { Height: > 0 } c) // 插入點常常只有 1 像素寬（甚至 0）
        {
            var z = AroundCaret(c, dpi);
            // 在輸入欄位裡：字會一路打到欄位右邊（所以插入點右邊整段都要讓開，寵物不會被一點一點推走），
            // 但不會打到欄位外面
            if (box is { } b && b.Contains(c.Left, c.Top))
            {
                var limited = new RectD(Math.Max(z.Left, b.Left), Math.Max(z.Top, b.Top), b.Right, Math.Min(z.Bottom, b.Bottom));
                if (!limited.IsEmpty) return (limited, "文字插入點（限制在輸入欄位裡）");
            }
            return (z, "文字插入點");
        }
        if (box is { } only) return (only, "輸入欄位");
        if (point is { } p) return (AroundPoint(p, dpi), "最後點擊的位置");
        return null;
    }
}

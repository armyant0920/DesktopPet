using System.Text.Json.Nodes;

namespace DesktopPet.Core.Editing;

/// <summary>
/// 編輯中的像素圖：一格一個調色盤字元（'.' = 透明），加上「對齊點」。
/// 像素編輯器的畫筆、填色、直線、翻轉、移動都在這裡（純邏輯，有測試）；
/// 和 pet.json 的 stamp（<c>{ "rows": [...], "pivot": [x, y] }</c>）互相轉換。
/// </summary>
public sealed class PixelArt
{
    /// <summary>透明。</summary>
    public const char Clear = '.';
    /// <summary>畫布最大的邊長。</summary>
    public const int MaxSize = 48;

    private char[] _cells;

    public PixelArt(int width, int height, int? pivotX = null, int? pivotY = null)
    {
        if (width < 1 || height < 1 || width > MaxSize || height > MaxSize)
            throw new ArgumentException($"像素圖的大小必須在 1～{MaxSize} 之間");
        Width = width;
        Height = height;
        _cells = Enumerable.Repeat(Clear, width * height).ToArray();
        PivotX = pivotX ?? width / 2;
        PivotY = pivotY ?? height / 2;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>對齊點（stamp 的 pivot）：畫到寵物身上時，這一格對準眼睛中心、配件的接點等。可以在畫布外。</summary>
    public int PivotX { get; set; }
    public int PivotY { get; set; }

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    /// <summary>某一格的字元；畫布外 = 透明，設定畫布外的格子不會有作用。</summary>
    public char this[int x, int y]
    {
        get => InBounds(x, y) ? _cells[y * Width + x] : Clear;
        set
        {
            if (InBounds(x, y)) _cells[y * Width + x] = Normalize(value);
        }
    }

    private static char Normalize(char c) => Graphics.Stamp.IsTransparent(c) ? Clear : c;

    public bool IsEmpty => _cells.All(c => c == Clear);

    /// <summary>用到的調色盤字元（不含透明）。</summary>
    public IEnumerable<char> UsedKeys => _cells.Where(c => c != Clear).Distinct();

    public PixelArt Clone()
    {
        var p = new PixelArt(Width, Height, PivotX, PivotY);
        _cells.CopyTo(p._cells, 0);
        return p;
    }

    /// <summary>大小、對齊點、內容都一樣。</summary>
    public bool SameAs(PixelArt? other)
        => other != null && other.Width == Width && other.Height == Height && other.PivotX == PivotX && other.PivotY == PivotY
           && other._cells.AsSpan().SequenceEqual(_cells);

    // ───────── 畫 ─────────

    /// <summary>左右對稱的另一格（以畫布中線為軸）。</summary>
    public int MirrorX(int x) => Width - 1 - x;

    /// <summary>點一格。<paramref name="mirror"/> = 同時畫左右對稱的那一格。回傳有沒有改變。</summary>
    public bool Plot(int x, int y, char key, bool mirror = false)
    {
        bool changed = Put(x, y, key);
        if (mirror) changed |= Put(MirrorX(x), y, key);
        return changed;
    }

    private bool Put(int x, int y, char key)
    {
        if (!InBounds(x, y)) return false;
        key = Normalize(key);
        ref char cell = ref _cells[y * Width + x];
        if (cell == key) return false;
        cell = key;
        return true;
    }

    /// <summary>畫直線（Bresenham，像素邊角相連，沒有多餘的格子）。</summary>
    public bool Line(int x0, int y0, int x1, int y1, char key, bool mirror = false)
    {
        bool changed = false;
        foreach (var (x, y) in LinePoints(x0, y0, x1, y1)) changed |= Plot(x, y, key, mirror);
        return changed;
    }

    /// <summary>直線經過的格子（給編輯器畫預覽）。</summary>
    public static IEnumerable<(int X, int Y)> LinePoints(int x0, int y0, int x1, int y1)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            yield return (x0, y0);
            if (x0 == x1 && y0 == y1) yield break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    /// <summary>油漆桶：把相連（上下左右）的同色區域換成 <paramref name="key"/>。</summary>
    public bool Fill(int x, int y, char key, bool mirror = false)
    {
        bool changed = FloodFrom(x, y, key);
        if (mirror) changed |= FloodFrom(MirrorX(x), y, key);
        return changed;
    }

    private bool FloodFrom(int x, int y, char key)
    {
        if (!InBounds(x, y)) return false;
        key = Normalize(key);
        char target = this[x, y];
        if (target == key) return false;
        var stack = new Stack<(int, int)>();
        stack.Push((x, y));
        while (stack.Count > 0)
        {
            var (cx, cy) = stack.Pop();
            if (!InBounds(cx, cy) || _cells[cy * Width + cx] != target) continue;
            _cells[cy * Width + cx] = key;
            stack.Push((cx + 1, cy));
            stack.Push((cx - 1, cy));
            stack.Push((cx, cy + 1));
            stack.Push((cx, cy - 1));
        }
        return true;
    }

    /// <summary>把畫面上所有的 <paramref name="from"/> 換成 <paramref name="to"/>（換色）。</summary>
    public bool Replace(char from, char to)
    {
        from = Normalize(from);
        to = Normalize(to);
        bool changed = false;
        for (int i = 0; i < _cells.Length; i++)
            if (_cells[i] == from && from != to) { _cells[i] = to; changed = true; }
        return changed;
    }

    public bool ClearAll()
    {
        if (IsEmpty) return false;
        Array.Fill(_cells, Clear);
        return true;
    }

    // ───────── 整張 ─────────

    /// <summary>左右翻轉（以畫布中線為軸，對齊點不動）。</summary>
    public void FlipX()
    {
        for (int y = 0; y < Height; y++)
            Array.Reverse(_cells, y * Width, Width);
    }

    /// <summary>上下翻轉（以畫布中線為軸，對齊點不動）。</summary>
    public void FlipY()
    {
        for (int y = 0; y < Height / 2; y++)
            for (int x = 0; x < Width; x++)
                (_cells[y * Width + x], _cells[(Height - 1 - y) * Width + x]) = (_cells[(Height - 1 - y) * Width + x], _cells[y * Width + x]);
    }

    /// <summary>整張圖往某個方向移動，超出邊緣的從另一邊繞回來（不會弄丟）。對齊點不動。</summary>
    public void Shift(int dx, int dy)
    {
        var old = (char[])_cells.Clone();
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int nx = ((x + dx) % Width + Width) % Width;
                int ny = ((y + dy) % Height + Height) % Height;
                _cells[ny * Width + nx] = old[y * Width + x];
            }
    }

    /// <summary>
    /// 換畫布大小：原本的對齊點移到 (<paramref name="pivotX"/>, <paramref name="pivotY"/>)，內容跟著對齊點走；
    /// 超出新畫布的部分會被裁掉。
    /// </summary>
    public PixelArt Resized(int width, int height, int pivotX, int pivotY)
    {
        var p = new PixelArt(width, height, pivotX, pivotY);
        int ox = pivotX - PivotX, oy = pivotY - PivotY;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                p[x + ox, y + oy] = _cells[y * Width + x];
        return p;
    }

    /// <summary>有畫東西的範圍（全空 = null）。</summary>
    public (int X, int Y, int Width, int Height)? Bounds()
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (_cells[y * Width + x] != Clear)
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
        return maxX < 0 ? null : (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    public string[] Rows()
    {
        var rows = new string[Height];
        for (int y = 0; y < Height; y++) rows[y] = new string(_cells, y * Width, Width);
        return rows;
    }

    // ───────── 和 stamp 互相轉換 ─────────

    /// <summary>
    /// 轉成 pet.json 的 stamp：只留有畫東西的範圍，對齊點跟著換算（所以畫在畫布的哪裡都對得上）。
    /// 全空時是一個透明的格子。
    /// </summary>
    public JsonObject ToStamp()
    {
        if (Bounds() is not { } b) return new JsonObject { ["rows"] = new JsonArray("."), ["pivot"] = new JsonArray(0.0, 0.0) };
        var rows = new JsonArray();
        for (int y = b.Y; y < b.Y + b.Height; y++)
            rows.Add(new string(_cells, y * Width + b.X, b.Width));
        return new JsonObject { ["rows"] = rows, ["pivot"] = new JsonArray((double)(PivotX - b.X), (double)(PivotY - b.Y)) };
    }

    /// <summary>從 stamp 讀進來（大小剛好；沒寫 pivot 時是中心，和引擎一樣）。</summary>
    public static PixelArt FromStamp(JsonNode? stamp)
    {
        var rows = DecoJson.Rows(stamp) ?? new List<string>();
        int h = Math.Clamp(rows.Count, 1, MaxSize);
        int w = Math.Clamp(rows.Count == 0 ? 1 : rows.Max(r => r.Length), 1, MaxSize);
        int px = w / 2, py = h / 2;
        if ((stamp as JsonObject)?["pivot"] is JsonArray pv && pv.Count == 2)
        {
            px = (int)DecoJson.Num(pv[0], px);
            py = (int)DecoJson.Num(pv[1], py);
        }
        var art = new PixelArt(w, h, px, py);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w && x < rows[y].Length; x++)
                art[x, y] = rows[y][x];
        return art;
    }

    /// <summary>
    /// 把 stamp 放進一張畫布，讓它的對齊點落在 (<paramref name="pivotX"/>, <paramref name="pivotY"/>)。
    /// 放不下時畫布會變大（左右兩邊一起加寬，左右對稱的中線才不會跑掉）。
    /// </summary>
    public static PixelArt Place(JsonNode? stamp, int width, int height, int pivotX, int pivotY)
    {
        var src = FromStamp(stamp);
        int left = pivotX - src.PivotX, top = pivotY - src.PivotY;
        int needL = Math.Max(0, -left);
        int needR = Math.Max(0, left + src.Width - width);
        int needT = Math.Max(0, -top);
        int needB = Math.Max(0, top + src.Height - height);
        int side = Math.Max(needL, needR);
        int w = Math.Min(MaxSize, width + side * 2), h = Math.Min(MaxSize, height + needT + needB);
        return src.Resized(w, h, pivotX + side, pivotY + needT);
    }
}

/// <summary>
/// 復原／重做：每次修改前記下一份狀態（深複製），最多記 <see cref="Limit"/> 步。
/// </summary>
public sealed class UndoHistory<T> where T : class
{
    private readonly Func<T, T> _clone;
    private readonly List<T> _undo = new();
    private readonly List<T> _redo = new();

    public UndoHistory(Func<T, T> clone) => _clone = clone;

    public int Limit { get; init; } = 100;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>修改之前呼叫：記下目前的狀態（重做的紀錄會清掉）。</summary>
    public void Save(T current)
    {
        _undo.Add(_clone(current));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>上一個狀態（沒有 = null）。</summary>
    public T? Undo(T current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add(_clone(current));
        var s = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return s;
    }

    public T? Redo(T current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add(_clone(current));
        var s = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        return s;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}

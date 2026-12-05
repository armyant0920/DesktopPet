using System.Drawing.Drawing2D;
using DesktopPet.Core.Editing;

namespace DesktopPet.App.UI.Studio;

/// <summary>像素編輯器的工具。</summary>
internal enum PixelTool { Pen, Eraser, Fill, Line, Picker }

/// <summary>
/// 像素編輯器中間的畫布：把 <see cref="PixelArt"/> 放大成格子，用滑鼠畫。
/// 左鍵用目前的顏色、右鍵擦掉；透明的格子是棋盤格；十字是對齊點（眼睛中心、配件接點…）。
/// 畫的邏輯都在 Core 的 <see cref="PixelArt"/>，這裡只負責顯示與滑鼠。
/// </summary>
internal sealed class PixelCanvasBox : Control
{
    private PixelArt? _art;
    private (int X, int Y)? _hover;
    private (int X, int Y)? _last;
    private (int X, int Y)? _lineStart;
    private bool _erasing;
    private bool _drawing;
    private bool _changed;

    public PixelCanvasBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.FromArgb(0x3A, 0x3D, 0x45);
        TabStop = true;
    }

    /// <summary>畫在哪一張（null = 空白）。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public PixelArt? Art
    {
        get => _art;
        set
        {
            _art = value;
            Invalidate();
        }
    }

    /// <summary>淡淡地顯示在下面的另一格（例如特效的前一格）。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public PixelArt? Onion { get; set; }

    /// <summary>調色盤字元 → 顏色（找不到 = null）。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<char, Color?> ColorOf { get; set; } = _ => null;

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    /// <summary>目前的顏色（調色盤字元）。</summary>
    public char Ink { get; set; } = 'E';

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public PixelTool Tool { get; set; } = PixelTool.Pen;

    /// <summary>左右對稱著畫。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Mirror { get; set; }

    /// <summary>只能看不能畫（自動產生的影格）。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ReadOnly { get; set; }

    /// <summary>開始畫一筆之前（給復原記錄目前的樣子）。</summary>
    public event Action? StrokeStarting;
    /// <summary>畫面改變了（畫一筆的過程中會觸發很多次）。</summary>
    public event Action? Edited;
    /// <summary>畫完一筆。參數 = 這一筆有沒有改到東西。</summary>
    public event Action<bool>? StrokeEnded;
    /// <summary>滴管吸到一個顏色（'.' = 透明）。</summary>
    public event Action<char>? Picked;
    /// <summary>滑鼠移到哪一格（畫布外 = null），給狀態列顯示座標。</summary>
    public event Action<(int X, int Y)?>? HoverChanged;

    // ───────── 座標 ─────────

    private int CellSize
    {
        get
        {
            if (_art == null) return 1;
            int pad = LogicalToDeviceUnits(12);
            return Math.Max(3, Math.Min((ClientSize.Width - pad) / _art.Width, (ClientSize.Height - pad) / _art.Height));
        }
    }

    private Rectangle GridRect
    {
        get
        {
            if (_art == null) return Rectangle.Empty;
            int c = CellSize;
            int w = c * _art.Width, h = c * _art.Height;
            return new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }
    }

    private (int X, int Y)? CellAt(Point p)
    {
        if (_art == null) return null;
        var r = GridRect;
        int c = CellSize;
        if (p.X < r.Left || p.Y < r.Top) return null;
        int x = (p.X - r.Left) / c, y = (p.Y - r.Top) / c;
        return _art.InBounds(x, y) ? (x, y) : null;
    }

    // ───────── 畫面 ─────────

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_art == null) return;
        var r = GridRect;
        int c = CellSize;
        g.SmoothingMode = SmoothingMode.None;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;

        // 棋盤格（透明）
        using (var light = new SolidBrush(Color.FromArgb(0xF4, 0xF5, 0xF8)))
        using (var dark = new SolidBrush(Color.FromArgb(0xDD, 0xE0, 0xE7)))
            for (int y = 0; y < _art.Height; y++)
                for (int x = 0; x < _art.Width; x++)
                {
                    var cell = new Rectangle(r.Left + x * c, r.Top + y * c, c, c);
                    // 每格切成 2×2 的小棋盤，大格子也看得出是透明
                    int h = Math.Max(1, c / 2);
                    g.FillRectangle(light, cell);
                    g.FillRectangle(dark, cell.Left, cell.Top, h, h);
                    g.FillRectangle(dark, cell.Left + h, cell.Top + h, c - h, c - h);
                }

        // 前一格（淡淡的）
        if (Onion is { } onion && onion.Width == _art.Width && onion.Height == _art.Height)
            for (int y = 0; y < onion.Height; y++)
                for (int x = 0; x < onion.Width; x++)
                    if (onion[x, y] != PixelArt.Clear && ColorOf(onion[x, y]) is { } oc)
                    {
                        using var b = new SolidBrush(Color.FromArgb(70, oc));
                        g.FillRectangle(b, r.Left + x * c, r.Top + y * c, c, c);
                    }

        // 像素
        for (int y = 0; y < _art.Height; y++)
            for (int x = 0; x < _art.Width; x++)
            {
                char k = _art[x, y];
                if (k == PixelArt.Clear) continue;
                var col = ColorOf(k) ?? Color.Magenta;
                using var b = new SolidBrush(ReadOnly ? Color.FromArgb(Math.Min(col.A, (byte)150), col) : col);
                g.FillRectangle(b, r.Left + x * c, r.Top + y * c, c, c);
            }

        // 直線工具的預覽
        if (_lineStart is { } ls && _hover is { } he && Tool == PixelTool.Line && _drawing)
        {
            var col = _erasing ? Color.FromArgb(160, 255, 255, 255) : Color.FromArgb(180, ColorOf(Ink) ?? Color.Magenta);
            using var b = new SolidBrush(col);
            foreach (var (x, y) in PixelArt.LinePoints(ls.X, ls.Y, he.X, he.Y))
            {
                g.FillRectangle(b, r.Left + x * c, r.Top + y * c, c, c);
                if (Mirror) g.FillRectangle(b, r.Left + _art.MirrorX(x) * c, r.Top + y * c, c, c);
            }
        }

        // 格線
        if (c >= 6)
        {
            using var grid = new Pen(Color.FromArgb(40, 0, 0, 0));
            for (int x = 0; x <= _art.Width; x++) g.DrawLine(grid, r.Left + x * c, r.Top, r.Left + x * c, r.Bottom);
            for (int y = 0; y <= _art.Height; y++) g.DrawLine(grid, r.Left, r.Top + y * c, r.Right, r.Top + y * c);
        }

        // 左右對稱的中線
        if (Mirror)
        {
            using var axis = new Pen(Color.FromArgb(160, 0x2E, 0x7D, 0xD8), 2) { DashStyle = DashStyle.Dash };
            int mx = r.Left + r.Width / 2;
            g.DrawLine(axis, mx, r.Top - 4, mx, r.Bottom + 4);
        }

        // 對齊點
        {
            int px = r.Left + _art.PivotX * c + c / 2, py = r.Top + _art.PivotY * c + c / 2;
            using var pen = new Pen(Color.FromArgb(200, 0xE0, 0x3A, 0x5A), Math.Max(1, c / 8));
            int arm = Math.Max(4, c * 2 / 3);
            g.DrawLine(pen, px - arm, py, px + arm, py);
            g.DrawLine(pen, px, py - arm, px, py + arm);
        }

        // 滑鼠所在的格子
        if (_hover is { } hv && !ReadOnly)
        {
            using var pen = new Pen(Color.FromArgb(200, 0x10, 0x10, 0x10));
            g.DrawRectangle(pen, r.Left + hv.X * c, r.Top + hv.Y * c, c - 1, c - 1);
            if (Mirror && _art.MirrorX(hv.X) != hv.X)
                g.DrawRectangle(pen, r.Left + _art.MirrorX(hv.X) * c, r.Top + hv.Y * c, c - 1, c - 1);
        }

        using var border = new Pen(Color.FromArgb(0x20, 0x22, 0x28));
        g.DrawRectangle(border, r.Left - 1, r.Top - 1, r.Width + 1, r.Height + 1);
    }

    // ───────── 滑鼠 ─────────

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_art == null || ReadOnly || CellAt(e.Location) is not { } cell) return;
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        _erasing = e.Button == MouseButtons.Right || Tool == PixelTool.Eraser;
        if (Tool == PixelTool.Picker)
        {
            Picked?.Invoke(_art[cell.X, cell.Y]);
            return;
        }
        _drawing = true;
        _changed = false;
        Capture = true;
        StrokeStarting?.Invoke();
        char key = _erasing ? PixelArt.Clear : Ink;
        switch (Tool)
        {
            case PixelTool.Fill:
                Changed(_art.Fill(cell.X, cell.Y, key, Mirror));
                EndStroke();
                return;
            case PixelTool.Line:
                _lineStart = cell;
                Invalidate();
                return;
            default:
                Changed(_art.Plot(cell.X, cell.Y, key, Mirror));
                _last = cell;
                return;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cell = CellAt(e.Location);
        if (cell != _hover)
        {
            _hover = cell;
            HoverChanged?.Invoke(cell);
            Invalidate();
        }
        if (!_drawing || _art == null || cell is not { } c) return;
        if (Tool is PixelTool.Pen or PixelTool.Eraser && _last is { } last && last != c)
        {
            // 滑鼠移動很快時中間的格子也要畫到
            Changed(_art.Line(last.X, last.Y, c.X, c.Y, _erasing ? PixelArt.Clear : Ink, Mirror));
            _last = c;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_drawing || _art == null) return;
        if (Tool == PixelTool.Line && _lineStart is { } start)
        {
            var end = CellAt(e.Location) ?? _hover ?? start;
            Changed(_art.Line(start.X, start.Y, end.X, end.Y, _erasing ? PixelArt.Clear : Ink, Mirror));
        }
        EndStroke();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null)
        {
            _hover = null;
            HoverChanged?.Invoke(null);
            Invalidate();
        }
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        if (_drawing) EndStroke();
    }

    private void Changed(bool changed)
    {
        if (!changed) return;
        _changed = true;
        Invalidate();
        Edited?.Invoke();
    }

    private void EndStroke()
    {
        _drawing = false;
        _lineStart = null;
        _last = null;
        Capture = false;
        Invalidate();
        StrokeEnded?.Invoke(_changed);
    }

    /// <summary>把一張像素圖畫成小縮圖（影格按鈕用）。</summary>
    public static Bitmap Thumbnail(PixelArt art, Func<char, Color?> colorOf, int size)
    {
        var bmp = new Bitmap(size, size);
        int c = Math.Max(1, Math.Min(size / art.Width, size / art.Height));
        int ox = (size - c * art.Width) / 2, oy = (size - c * art.Height) / 2;
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(0xEE, 0xF0, 0xF4));
        for (int y = 0; y < art.Height; y++)
            for (int x = 0; x < art.Width; x++)
                if (art[x, y] != PixelArt.Clear && colorOf(art[x, y]) is { } col)
                {
                    using var b = new SolidBrush(col);
                    g.FillRectangle(b, ox + x * c, oy + y * c, c, c);
                }
        return bmp;
    }
}

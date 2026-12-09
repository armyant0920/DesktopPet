using DesktopPet.Core.Features.Jobs;
using DesktopPet.App.Platform;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.UI;

/// <summary>
/// 寵物頭上的小對話框：手上工作的標題、一句話、進度。點一下打開小卡。
/// 不搶焦點、不出現在工作列。
/// </summary>
internal sealed class JobBubble : Form
{
    private string _title = "", _text = "";
    private JobState _state;
    private bool _pending;
    /// <summary>看過的舊消息（滑鼠移過去時才顯示）：淡一點、標題後面寫「看過」，看得出不是新的。</summary>
    private bool _seen;
    private string _note = "";
    private double? _progress;
    private readonly Font _bold, _normal;
    private float _dpi = 1;

    /// <summary>使用者點了對話框。</summary>
    public event Action? Clicked;

    public JobBubble()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        Cursor = Cursors.Hand;
        BackColor = Color.FromArgb(255, 255, 253, 246);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        var baseFont = SystemFonts.MessageBoxFont ?? DefaultFont;
        _normal = new Font(baseFont.FontFamily, 9f);
        _bold = new Font(baseFont.FontFamily, 9f, FontStyle.Bold);
        Location = new Point(-32000, -32000);
        Size = new Size(10, 10);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void WndProc(ref Message m)
    {
        // 點了也不要變成前景視窗（不打斷正在打字的地方）
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left) Clicked?.Invoke();
    }

    public static Color StateColor(JobState s) => s switch
    {
        JobState.Working => Color.FromArgb(61, 123, 224),
        JobState.NeedsYou => Color.FromArgb(240, 128, 20),
        JobState.Done => Color.FromArgb(47, 174, 90),
        JobState.Failed => Color.FromArgb(224, 70, 61),
        _ => Color.FromArgb(150, 150, 150),
    };

    /// <summary>更新內容；有變化才重新排版。</summary>
    public void SetJob(Job job)
    {
        var text = job.Text ?? Job.StateName(job.State);
        bool seen = job.Seen && job.State is JobState.NeedsYou or JobState.Done or JobState.Failed;
        // 看過的舊消息：寫上是多久以前的（最後一次有新消息的時間）
        var note = seen ? "看過・" + JobCard.Ago(DateTime.Now - (job.History.Count > 0 ? job.History[^1].Time : job.StateSince)) : "";
        if (_title == job.Title && _text == text && _state == job.State && _pending == job.Pending && _progress == job.Progress && _seen == seen && _note == note) return;
        _title = job.Title;
        _text = text;
        _state = job.State;
        _pending = job.Pending;
        _progress = job.Progress;
        _seen = seen;
        _note = note;
        Relayout();
    }

    private string TitleLine => _note.Length > 0 ? $"{_title}（{_note}）" : _title;

    /// <summary>一句話最多顯示幾行（聊天訊息、回覆的開頭；更多的在小卡裡）。</summary>
    private const int MaxLines = 3;
    private const TextFormatFlags TextFlags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis;
    private int _textH;

    private void Relayout()
    {
        _dpi = DeviceDpi / 96f;
        int pad = (int)(8 * _dpi), maxW = (int)(260 * _dpi), dot = (int)(8 * _dpi);
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        var t1 = TextRenderer.MeasureText(TitleLine, _bold, new Size(maxW, 100), flags);
        var t2 = TextRenderer.MeasureText(_text, _normal, new Size(maxW, 1000), TextFlags);
        int lineH = TextRenderer.MeasureText("Ag", _normal).Height;
        _textH = Math.Clamp(t2.Height, lineH, lineH * MaxLines);
        int w = Math.Min(maxW, Math.Max(t1.Width + dot + (int)(4 * _dpi), t2.Width)) + pad * 2;
        int h = t1.Height + _textH + pad * 2 - (int)(2 * _dpi) + (_progress != null ? (int)(6 * _dpi) : 0) + (int)(6 * _dpi);
        Size = new Size(Math.Max(w, (int)(60 * _dpi)), h);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int pad = (int)(8 * _dpi), dot = (int)(8 * _dpi), tail = (int)(6 * _dpi);
        var color = StateColor(_state);
        var body = new Rectangle(0, 0, Width - 1, Height - 1 - tail);
        g.Clear(BackColor);
        using (var bg = new SolidBrush(BackColor))
        using (var pen = new Pen(_pending ? color : Color.FromArgb(200, 190, 160), _pending ? 2 * _dpi : 1))
        using (var path = Rounded(body, (int)(6 * _dpi)))
        {
            g.FillPath(bg, path);
            // 下面的小尖角（指向寵物）
            var cx = Width / 2;
            var tri = new[] { new Point(cx - tail, body.Bottom - 1), new Point(cx + tail, body.Bottom - 1), new Point(cx, Height - 1) };
            g.FillPolygon(bg, tri);
            g.DrawPath(pen, path);
            g.DrawLine(pen, tri[0], tri[2]);
            g.DrawLine(pen, tri[1], tri[2]);
            using var cover = new Pen(BackColor, 2 * _dpi);
            g.DrawLine(cover, tri[0].X + 2, body.Bottom, tri[1].X - 2, body.Bottom);
        }
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        int lineH = TextRenderer.MeasureText("Ag", _bold).Height;
        // 看過的：空心圓點、字淡一點
        if (_seen)
        {
            using var ring = new Pen(color, Math.Max(1, 1.5f * _dpi));
            g.DrawEllipse(ring, pad + 0.5f, pad + (lineH - dot) / 2 + 0.5f, dot - 1, dot - 1);
        }
        else
        {
            using var b = new SolidBrush(color);
            g.FillEllipse(b, pad, pad + (lineH - dot) / 2, dot, dot);
        }
        var titleColor = _seen ? Color.FromArgb(120, 112, 98) : Color.FromArgb(50, 44, 34);
        var textColor = _seen ? Color.FromArgb(130, 122, 108) : Color.FromArgb(70, 64, 54);
        TextRenderer.DrawText(g, TitleLine, _bold, new Rectangle(pad + dot + (int)(4 * _dpi), pad - (int)(1 * _dpi), Width - pad * 2 - dot, lineH), titleColor, flags);
        int y2 = pad + lineH - (int)(2 * _dpi);
        TextRenderer.DrawText(g, _text, _normal, new Rectangle(pad, y2, Width - pad * 2, _textH), textColor, TextFlags);
        if (_progress is { } p)
        {
            int y3 = y2 + _textH + (int)(1 * _dpi), bw = Width - pad * 2, bh = Math.Max(2, (int)(3 * _dpi));
            using var track = new SolidBrush(Color.FromArgb(230, 224, 205));
            using var fill = new SolidBrush(color);
            g.FillRectangle(track, pad, y3, bw, bh);
            g.FillRectangle(fill, pad, y3, (int)(bw * Math.Clamp(p, 0, 1)), bh);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // 圓角外面透明（用 Region 裁掉）
        int tail = (int)(6 * _dpi);
        var body = new Rectangle(0, 0, Width, Height - tail);
        using var path = Rounded(body, (int)(6 * _dpi));
        int cx = Width / 2;
        path.AddPolygon(new[] { new Point(cx - tail - 1, body.Bottom - 2), new Point(cx + tail + 1, body.Bottom - 2), new Point(cx, Height) });
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    private static System.Drawing.Drawing2D.GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>放在寵物頭上（<paramref name="anchorX"/>、<paramref name="bottom"/>：螢幕座標），不超出螢幕。</summary>
    public void PlaceAbove(int anchorX, int bottom)
    {
        var work = Screen.FromPoint(new Point(anchorX, bottom)).WorkingArea;
        int x = Math.Clamp(anchorX - Width / 2, work.Left + 2, Math.Max(work.Left + 2, work.Right - Width - 2));
        int y = Math.Max(work.Top + 2, bottom - Height);
        var loc = new Point(x, y);
        if (Location != loc) Location = loc;
        if (!Visible) Show(); // 前後順序由 FollowLayer 決定
    }

    private double _layerAt = double.NegativeInfinity;

    /// <summary>
    /// 跟著寵物在同一層：pet = 寵物的視窗（緊貼在牠上面）；IntPtr.Zero = 寵物在最上層，對話框也是。
    /// </summary>
    public void FollowLayer(IntPtr pet, IReadOnlySet<IntPtr> ours, double now)
    {
        if (!IsHandleCreated || !Visible) return;
        if (pet == IntPtr.Zero)
        {
            if ((GetWindowLong(Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) BringToTop();
            return;
        }
        if (now - _layerAt < 0.05) return;
        _layerAt = now;
        ZOrder.KeepAbove(Handle, pet, ours);
    }

    public void BringToTop()
    {
        if (IsHandleCreated && Visible)
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _bold.Dispose();
            _normal.Dispose();
        }
        base.Dispose(disposing);
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using DesktopPet.Core.Features.Notes;

namespace DesktopPet.App.UI;

/// <summary>
/// 貼在桌面上的便利貼：標題列拖動、右下角改大小、直接打字（停手一下就存）。
/// 平常和寵物一樣待在桌面這一層（你在用的視窗都在它前面，由 App 的 <c>KeepStickiesDown</c> 放回去）；點它時才到前面。
/// 這裡只負責顯示與操作，存檔、提醒都交給 App（<see cref="TextEdited"/>、<see cref="Moved"/>、<see cref="Command"/>）。
/// </summary>
internal sealed class StickyNote : Form
{
    private readonly Panel _head, _foot, _grip;
    private readonly RichTextBox _text;
    private readonly Label _when;
    private readonly Button _done, _more, _close;
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 700 };
    private readonly ToolTip _tips = new();
    private bool _applying;
    private string _lastText = "";
    private bool _repeat;

    public string NoteId { get; }

    /// <summary>打字停下來了（或離開便利貼）：新的文字。</summary>
    public event Action<StickyNote, string>? TextEdited;
    /// <summary>拖動、改大小結束。</summary>
    public event Action<StickyNote>? Moved;
    /// <summary>
    /// 按了按鈕或選單：done（完成）、unstick（收回來）、delete、due（設定提醒）、panel（在控制面板打開）、ontop、color:名字。
    /// </summary>
    public event Action<StickyNote, string>? Command;
    /// <summary>失去焦點（App 把它放回桌面這一層）。</summary>
    public event Action<StickyNote>? Unfocused;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool OnTop { get; private set; }

    public StickyNote(string noteId)
    {
        NoteId = noteId;
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(Px(120), Px(80));
        Text = "便利貼";
        KeyPreview = true;

        var baseFont = SystemFonts.MessageBoxFont ?? DefaultFont;
        Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
        var small = new Font(baseFont.FontFamily, 8.5f);

        _head = new Panel { Dock = DockStyle.Top, Height = Px(22), Cursor = Cursors.SizeAll };
        _close = HeadButton("×", "收回來（只在控制面板裡，不貼在桌面）");
        _more = HeadButton("⋯", "更多：提醒時間、顏色、放在最上層、刪除…");
        _done = HeadButton("✓", "完成");
        _head.Controls.AddRange(new Control[] { _done, _more, _close });
        _head.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) Drag(HTCAPTION); };

        _text = new RichTextBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical,
            Font = Font, ShortcutsEnabled = true, MaxLength = NoteStore.MaxText,
        };
        _text.TextChanged += (_, _) =>
        {
            if (_applying) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        // 貼上只貼文字（不要把網頁、Word 的格式帶進來）
        _text.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.V || e.Shift && e.KeyCode == Keys.Insert)
            {
                e.SuppressKeyPress = true;
                if (Clipboard.ContainsText()) _text.SelectedText = Clipboard.GetText().Replace("\r\n", "\n");
            }
        };
        _saveTimer.Tick += (_, _) => Flush();

        _foot = new Panel { Dock = DockStyle.Bottom, Height = Px(18) };
        _when = new Label { Dock = DockStyle.Fill, Font = small, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Px(6), 0, 0, 0) };
        _grip = new Panel { Dock = DockStyle.Right, Width = Px(14), Cursor = Cursors.SizeNWSE };
        _grip.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(90, ForeColor), 1);
            int w = _grip.Width, h = _grip.Height;
            for (int i = 4; i <= 10; i += 3) e.Graphics.DrawLine(pen, w - 2, h - i, w - i, h - 2);
        };
        _grip.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) Drag(HTBOTTOMRIGHT); };
        _foot.Controls.Add(_when);
        _foot.Controls.Add(_grip);

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Px(8), Px(2), Px(4), 0) };
        body.Controls.Add(_text);
        Controls.Add(body);
        Controls.Add(_foot);
        Controls.Add(_head);
        ResumeLayout(true);

        _close.Click += (_, _) => Command?.Invoke(this, "unstick");
        _done.Click += (_, _) => Command?.Invoke(this, "done");
        _more.Click += (_, _) => MoreMenu().Show(_more, new Point(0, _more.Height));
        ResizeEnd += (_, _) => Moved?.Invoke(this);
        Deactivate += (_, _) =>
        {
            Flush();
            Unfocused?.Invoke(this);
        };
    }

    private Button HeadButton(string text, string tip)
    {
        var b = new Button
        {
            Text = text, Dock = DockStyle.Right, Width = Px(24), FlatStyle = FlatStyle.Flat, TabStop = false,
            Font = new Font("Segoe UI Symbol", 9f), Cursor = Cursors.Hand, UseMnemonic = false,
        };
        b.FlatAppearance.BorderSize = 0;
        _tips.SetToolTip(b, tip);
        return b;
    }

    private ContextMenuStrip MoreMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add("設定提醒時間…", null, (_, _) => Command?.Invoke(this, "due"));
        var colors = new ToolStripMenuItem("顏色");
        foreach (var c in NoteColors.All)
        {
            var name = c.Name;
            var item = new ToolStripMenuItem(c.Label, Swatch(c.Back), (_, _) => Command?.Invoke(this, "color:" + name));
            colors.DropDownItems.Add(item);
        }
        m.Items.Add(colors);
        var top = new ToolStripMenuItem("放在所有視窗前面", null, (_, _) => Command?.Invoke(this, "ontop")) { Checked = OnTop };
        m.Items.Add(top);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("在控制面板打開", null, (_, _) => Command?.Invoke(this, "panel"));
        m.Items.Add("收回來（不貼在桌面）", null, (_, _) => Command?.Invoke(this, "unstick"));
        m.Items.Add("刪除…", null, (_, _) => Command?.Invoke(this, "delete"));
        m.Closed += (_, _) => BeginInvoke(m.Dispose);
        return m;
    }

    private static Bitmap Swatch(string hex)
    {
        var bmp = new Bitmap(14, 14);
        using var g = Graphics.FromImage(bmp);
        using var b = new SolidBrush(ColorTranslator.FromHtml(hex));
        g.FillRectangle(b, 1, 1, 12, 12);
        g.DrawRectangle(Pens.Gray, 1, 1, 11, 11);
        return bmp;
    }

    /// <summary>顯示便利貼的內容（你正在打字時不蓋掉文字）。</summary>
    public void Apply(Note n, string? when, bool overdue)
    {
        var (_, _, back, ink) = NoteColors.Of(n.Color);
        var bg = ColorTranslator.FromHtml(back);
        var fg = ColorTranslator.FromHtml(ink);
        var headBg = ControlPaint.Dark(bg, 0.02f);
        if (BackColor != bg)
        {
            BackColor = bg;
            ForeColor = fg;
            foreach (Control c in new Control[] { _text, _when, _foot, _grip }) { c.BackColor = bg; c.ForeColor = fg; }
            _head.BackColor = headBg;
            foreach (var b in new[] { _done, _more, _close })
            {
                b.BackColor = headBg;
                b.ForeColor = fg;
                b.FlatAppearance.MouseOverBackColor = ControlPaint.Dark(bg, 0.08f);
            }
            _grip.Invalidate();
        }
        if (!_text.Focused && n.Text != _lastText)
        {
            _applying = true;
            _text.Text = n.Text;
            _applying = false;
            _lastText = n.Text;
        }
        _repeat = n.Repeat != NoteRepeat.None;
        _done.Visible = !_repeat;
        _when.Text = when != null ? (_repeat ? "↻ " : "⏰ ") + when : "";
        _when.ForeColor = overdue ? Color.FromArgb(200, 40, 30) : fg;
        _foot.Visible = true;
        if (n.Sticky is { } s && OnTop != s.OnTop)
        {
            OnTop = s.OnTop;
            TopMost = s.OnTop;
        }
    }

    /// <summary>把還沒存的文字交出去。</summary>
    public void Flush()
    {
        _saveTimer.Stop();
        var text = _text.Text.Replace("\r\n", "\n");
        if (text == _lastText) return;
        _lastText = text;
        TextEdited?.Invoke(this, text);
    }

    /// <summary>打開時游標放在文字最後面（剛新增的便利貼）。</summary>
    public void FocusText()
    {
        Activate();
        _text.Focus();
        _text.SelectionStart = _text.TextLength;
    }

    private int Px(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW; // 不出現在 Alt+Tab
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ControlPaint.Dark(BackColor, 0.15f));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _saveTimer.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Drag(int hit)
    {
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)hit, IntPtr.Zero);
    }

    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int CS_DROPSHADOW = 0x00020000;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private const int HTBOTTOMRIGHT = 17;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}

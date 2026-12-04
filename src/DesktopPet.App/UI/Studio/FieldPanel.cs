using System.Globalization;
using DesktopPet.Core.Editing;
using DesktopPet.Core.Graphics;

namespace DesktopPet.App.UI.Studio;

/// <summary>
/// 工作室右邊的欄位清單：每一列 = 名稱、編輯器（滑桿、顏色、文字…）、「↺ 恢復繼承」按鈕。
/// 粗體的名稱 = 這隻寵物自己改過的值；沒改過的會跟著父寵物變。
/// </summary>
internal sealed class FieldPanel : TableLayoutPanel
{
    private readonly List<Row> _rows = new();
    private readonly List<Control> _actionButtons = new();
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 400 };
    private readonly Font _bold;
    private PetDraft? _draft;
    private bool _loading;
    private bool _readOnly;

    /// <summary>區塊上的按鈕被按下（例如一鍵配色）。</summary>
    public event Action<string>? ActionRequested;

    public FieldPanel()
    {
        ColumnCount = 3;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Padding = new Padding(4, 0, 4, 8);
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _bold = new Font(Font, FontStyle.Bold);
        Build();
    }

    private void Build()
    {
        SuspendLayout();
        foreach (var section in EditorFields.All)
        {
            var title = new Label
            {
                Text = section.Title,
                AutoSize = true,
                Font = new Font(Font.FontFamily, Font.Size * 1.15f, FontStyle.Bold),
                Margin = new Padding(0, 14, 0, 2),
            };
            AddFullRow(title);
            if (section.Note != null)
                AddFullRow(new Label { Text = section.Note, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 4), MaximumSize = new Size(330, 0) });
            if (section.Actions is { Length: > 0 } actions)
            {
                var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 4) };
                foreach (var (id, text, help) in actions)
                {
                    var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 2, 6, 2) };
                    b.Click += (_, _) => ActionRequested?.Invoke(id);
                    _tips.SetToolTip(b, help);
                    _actionButtons.Add(b);
                    flow.Controls.Add(b);
                }
                AddFullRow(flow);
            }
            foreach (var f in section.Fields) AddField(f);
        }
        ResumeLayout(true);
    }

    private void AddFullRow(Control c)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount++);
        SetColumnSpan(c, 3);
    }

    private void AddField(Field f)
    {
        var label = new Label { Text = f.Label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) };
        Control editor = f.Kind switch
        {
            FieldKind.Text => MakeText(f),
            FieldKind.Number or FieldKind.Integer => MakeNumber(f),
            FieldKind.Color => MakeColor(f),
            FieldKind.Choice => MakeChoice(f),
            FieldKind.Bool => MakeBool(f),
            _ => throw new NotSupportedException(f.Kind.ToString()),
        };
        editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        var reset = new Button
        {
            Text = "↺",
            Width = 28,
            Height = 24,
            FlatStyle = FlatStyle.Flat,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(4, 2, 0, 2),
            Visible = false,
        };
        reset.FlatAppearance.BorderSize = 0;
        reset.Click += (_, _) =>
        {
            if (_draft == null || _readOnly) return;
            _draft.Reset(f.Path);
        };
        _tips.SetToolTip(reset, "恢復成繼承的值（不再自己指定）");
        if (f.Help.Length > 0)
        {
            _tips.SetToolTip(label, f.Help);
            _tips.SetToolTip(editor, f.Help);
        }
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(label, 0, RowCount);
        Controls.Add(editor, 1, RowCount);
        Controls.Add(reset, 2, RowCount);
        RowCount++;
        _rows.Add(new Row(f, label, editor, reset));
    }

    // ───────── 編輯器 ─────────

    private Control MakeText(Field f)
    {
        var box = new TextBox();
        box.TextChanged += (_, _) =>
        {
            if (_loading || _draft == null || _readOnly) return;
            _draft.SetString(f.Path, box.Text);
        };
        return box;
    }

    private Control MakeNumber(Field f)
    {
        var editor = new NumberEditor(f);
        editor.ValueCommitted += v =>
        {
            if (_loading || _draft == null || _readOnly) return;
            _draft.SetNumber(f.Path, v, f.Kind == FieldKind.Integer ? 0 : 3);
        };
        return editor;
    }

    private Control MakeColor(Field f)
    {
        var b = new Button { FlatStyle = FlatStyle.Flat, Height = 26, TextAlign = ContentAlignment.MiddleCenter };
        b.FlatAppearance.BorderColor = SystemColors.ControlDark;
        b.Click += (_, _) =>
        {
            if (_draft == null || _readOnly) return;
            uint old = _draft.GetColor(f.ColorKey) ?? 0xFF808080;
            using var dlg = new ColorDialog { FullOpen = true, AnyColor = true, Color = ToColor(old), CustomColors = PaletteAsCustomColors() };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            // 保留原本的透明度（例如半透明的腮紅）
            uint c = (old & 0xFF000000u) | ((uint)dlg.Color.ToArgb() & 0x00FFFFFFu);
            _draft.SetColor(f.ColorKey, c);
        };
        return b;
    }

    private Control MakeChoice(Field f)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var (_, text) in f.Choices!) combo.Items.Add(text);
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _draft == null || _readOnly || combo.SelectedIndex < 0) return;
            _draft.SetString(f.Path, f.Choices[combo.SelectedIndex].Value);
        };
        return combo;
    }

    private Control MakeBool(Field f)
    {
        var check = new CheckBox { AutoSize = true, Text = "" };
        check.CheckedChanged += (_, _) =>
        {
            if (_loading || _draft == null || _readOnly) return;
            _draft.SetBool(f.Path, check.Checked);
        };
        return check;
    }

    private int[] PaletteAsCustomColors()
    {
        // ColorDialog 的自訂色是 0x00BBGGRR
        var keys = new[] { 'K', 'k', '1', '2', '3', '4', '5', 'E', 'W', 'M', 'P' };
        return keys.Select(k => _draft?.GetColor(k) is { } c ? Argb.B(c) << 16 | Argb.G(c) << 8 | Argb.R(c) : 0xFFFFFF)
            .Concat(Enumerable.Repeat(0xFFFFFF, 16)).Take(16).ToArray();
    }

    // ───────── 資料 ↔ 畫面 ─────────

    /// <summary>換成另一隻寵物（null = 清空）。</summary>
    public void Bind(PetDraft? draft, bool readOnly)
    {
        _draft = draft;
        _readOnly = readOnly;
        foreach (var b in _actionButtons) b.Enabled = draft != null && !readOnly;
        RefreshValues();
    }

    /// <summary>從草稿重新讀取所有值（草稿改變後呼叫）。</summary>
    public void RefreshValues()
    {
        _loading = true;
        SuspendLayout();
        try
        {
            foreach (var r in _rows) Load(r);
        }
        finally
        {
            ResumeLayout(true);
            _loading = false;
        }
    }

    private void Load(Row r)
    {
        var d = _draft;
        var f = r.Field;
        bool overridden = d != null && d.IsOverridden(f.Path);
        r.Label.Font = overridden ? _bold : Font;
        r.Reset.Visible = overridden && !_readOnly;
        r.Editor.Enabled = d != null && !_readOnly;
        if (d == null) return;
        switch (r.Editor)
        {
            case TextBox t:
                var s = d.GetString(f.Path) ?? "";
                if (t.Text != s) t.Text = s;
                break;
            case NumberEditor n:
                n.Value = d.GetNumber(f.Path, f.Fallback);
                break;
            case Button b:
                var c = d.GetColor(f.ColorKey);
                b.BackColor = c is { } cc ? Color.FromArgb(255, Argb.R(cc), Argb.G(cc), Argb.B(cc)) : SystemColors.Control;
                b.ForeColor = c is { } lum && PaletteGenerator.Luma(lum) < 0.5 ? Color.White : Color.Black;
                b.Text = c is { } hex ? Argb.ToHex(hex).ToUpperInvariant() : "（沒有）";
                break;
            case ComboBox cb:
                var v = d.GetString(f.Path);
                cb.SelectedIndex = Array.FindIndex(f.Choices!, x => x.Value == v);
                break;
            case CheckBox ch:
                ch.Checked = d.GetBool(f.Path);
                break;
        }
    }

    private static Color ToColor(uint c) => Color.FromArgb(255, Argb.R(c), Argb.G(c), Argb.B(c));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
            _bold.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record Row(Field Field, Label Label, Control Editor, Button Reset);
}

/// <summary>滑桿 + 數字輸入框。數字框可以輸入超出滑桿範圍的值。</summary>
internal sealed class NumberEditor : TableLayoutPanel
{
    private const int Steps = 200;
    private readonly Field _field;
    private readonly WheelSafeTrackBar _bar;
    private readonly WheelSafeNumeric _num;
    private bool _setting;

    /// <summary>使用者改了值（程式設定 <see cref="Value"/> 時不會觸發）。</summary>
    public event Action<double>? ValueCommitted;

    public NumberEditor(Field f)
    {
        _field = f;
        bool integer = f.Kind == FieldKind.Integer;
        ColumnCount = 2;
        RowCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0, 1, 0, 1);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _bar = new WheelSafeTrackBar
        {
            Minimum = 0,
            Maximum = integer ? (int)Math.Round(f.Max - f.Min) : Steps,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Height = 26,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
        };
        _bar.SmallChange = 1;
        _bar.LargeChange = Math.Max(1, _bar.Maximum / 10);

        double span = f.Max - f.Min;
        _num = new WheelSafeNumeric
        {
            DecimalPlaces = integer ? 0 : span <= 2 ? 2 : 1,
            Increment = integer ? 1 : (decimal)(span <= 2 ? 0.01 : 0.1),
            Minimum = (decimal)(f.Min >= 0 ? 0 : f.Min - span * 2),
            Maximum = (decimal)(f.Max + span * 4),
            Width = 64,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(6, 2, 0, 2),
            TextAlign = HorizontalAlignment.Right,
        };
        Controls.Add(_bar, 0, 0);
        Controls.Add(_num, 1, 0);

        _bar.Scroll += (_, _) =>
        {
            if (_setting) return;
            double v = FromBar(_bar.Value);
            Set(v, fromBar: true);
            ValueCommitted?.Invoke(v);
        };
        _num.ValueChanged += (_, _) =>
        {
            if (_setting) return;
            double v = (double)_num.Value;
            Set(v, fromBar: false);
            ValueCommitted?.Invoke(v);
        };
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => (double)_num.Value;
        set => Set(value, fromBar: false);
    }

    private double FromBar(int pos)
        => _field.Kind == FieldKind.Integer ? _field.Min + pos : _field.Min + (_field.Max - _field.Min) * pos / Steps;

    private int ToBar(double v)
    {
        double t = Math.Clamp((v - _field.Min) / (_field.Max - _field.Min), 0, 1);
        return (int)Math.Round(t * _bar.Maximum);
    }

    private void Set(double v, bool fromBar)
    {
        _setting = true;
        try
        {
            var d = (decimal)Math.Round(v, _num.DecimalPlaces);
            d = Math.Clamp(d, _num.Minimum, _num.Maximum);
            if (_num.Value != d) _num.Value = d;
            if (!fromBar)
            {
                int pos = ToBar(v);
                if (_bar.Value != pos) _bar.Value = pos;
            }
        }
        finally { _setting = false; }
    }

    public override string ToString() => _num.Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// 滾輪捲動清單時，滑過滑桿不要改到值：沒有取得焦點時，把滾輪交給外層捲動。
/// </summary>
internal static class WheelForward
{
    public static void ScrollParent(Control c, int delta)
    {
        for (var p = c.Parent; p != null; p = p.Parent)
        {
            if (p is ScrollableControl { AutoScroll: true } s)
            {
                var pos = s.AutoScrollPosition;
                int step = SystemInformation.MouseWheelScrollLines * c.LogicalToDeviceUnits(16);
                s.AutoScrollPosition = new Point(-pos.X, Math.Max(0, -pos.Y - delta / 120 * step));
                return;
            }
        }
    }
}

internal sealed class WheelSafeTrackBar : TrackBar
{
    private const int WM_MOUSEWHEEL = 0x020A;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEWHEEL && !Focused)
        {
            WheelForward.ScrollParent(this, (short)((long)m.WParam >> 16 & 0xFFFF));
            return;
        }
        base.WndProc(ref m);
    }
}

internal sealed class WheelSafeNumeric : NumericUpDown
{
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!ContainsFocus)
        {
            if (e is HandledMouseEventArgs h) h.Handled = true;
            WheelForward.ScrollParent(this, e.Delta);
            return;
        }
        base.OnMouseWheel(e);
    }
}

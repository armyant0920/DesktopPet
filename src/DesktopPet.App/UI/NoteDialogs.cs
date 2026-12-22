using DesktopPet.Core.Features.Notes;

namespace DesktopPet.App.UI;

/// <summary>
/// 寵物右鍵「記一下…」：打一段話，裡面的時間（「明天 9 點」「30 分鐘後」「每天 8:30」）自動變成提醒，
/// 下面即時顯示抓到的時間，抓錯了可以勾「不要提醒」。Ctrl+Enter 記下來。
/// </summary>
internal sealed class NoteInputDialog : Form
{
    private readonly TextBox _text;
    private readonly Label _preview;
    private readonly CheckBox _stick, _noTime;
    private readonly Button _ok;

    public string NoteText => _text.Text.Trim();
    public bool Stick => _stick.Checked;
    /// <summary>勾了「不要提醒」：文字照原樣記下來，不抓時間。</summary>
    public bool NoTime => _noTime.Checked;

    public NoteInputDialog(string petName)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"記一下（{petName}幫你記）";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(380, 210);
        Padding = new Padding(12, 10, 12, 8);
        KeyPreview = true;

        _text = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            MaxLength = NoteStore.MaxText, PlaceholderText = "例如：明天下午 3 點 交報表、30 分鐘後 開會、每天 9 點 吃藥",
        };
        _preview = new Label { Dock = DockStyle.Bottom, Height = 26, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(110, 100, 80) };
        var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 28, WrapContents = false };
        _noTime = new CheckBox { Text = "不要提醒（只記下來）", AutoSize = true };
        _stick = new CheckBox { Text = "貼到桌面", AutoSize = true };
        options.Controls.AddRange(new Control[] { _stick, _noTime });

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        _ok = new Button { Text = "記下來", DialogResult = DialogResult.OK, AutoSize = true, Enabled = false };
        buttons.Controls.AddRange(new Control[] { cancel, _ok });

        Controls.Add(_text);
        Controls.Add(_preview);
        Controls.Add(options);
        Controls.Add(buttons);
        CancelButton = cancel;
        ResumeLayout(true);

        _text.TextChanged += (_, _) => UpdatePreview();
        _noTime.CheckedChanged += (_, _) => UpdatePreview();
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Enter && _ok.Enabled)
            {
                e.SuppressKeyPress = true;
                DialogResult = DialogResult.OK;
            }
        };
        UpdatePreview();
    }

    /// <summary>放在某個點的上面（寵物頭上），不超出螢幕。</summary>
    public void PlaceNear(Point p)
    {
        var work = Screen.FromPoint(p).WorkingArea;
        int x = Math.Max(work.Left + 4, Math.Min(p.X - Width / 2, work.Right - Width - 4));
        int y = p.Y - Height - 8;
        if (y < work.Top + 4) y = Math.Max(work.Top + 4, Math.Min(work.Bottom - Height - 4, p.Y + 8));
        Location = new Point(x, y);
    }

    private void UpdatePreview()
    {
        _ok.Enabled = _text.Text.Trim().Length > 0;
        var q = _noTime.Checked ? null : QuickTime.Parse(_text.Text, DateTime.Now);
        _noTime.Visible = q != null || _noTime.Checked;
        _preview.Text = q == null
            ? (_text.Text.Trim().Length == 0 ? "可以寫「明天 9 點」「30 分鐘後」「每天 8:30」，會自動設好提醒。" : "沒有提醒，只記下來。")
            : $"⏰ {QuickTime.Describe(q, DateTime.Now)} 提醒你：{q.Text}";
    }
}

/// <summary>設定便利貼的提醒時間：日期時間、重複方式，或拿掉提醒。</summary>
internal sealed class NoteTimeDialog : Form
{
    private readonly DateTimePicker _date, _time;
    private readonly ComboBox _repeat;

    private static readonly (NoteRepeat Value, string Label)[] Repeats =
    {
        (NoteRepeat.None, "不重複"), (NoteRepeat.Daily, "每天"), (NoteRepeat.Weekdays, "平日（一到五）"),
        (NoteRepeat.Weekly, "每週"), (NoteRepeat.Monthly, "每月"),
    };

    /// <summary>按了「拿掉提醒」。</summary>
    public bool Clear { get; private set; }
    public DateTime Due => _date.Value.Date.AddHours(_time.Value.Hour).AddMinutes(_time.Value.Minute);
    public NoteRepeat Repeat => Repeats[Math.Max(0, _repeat.SelectedIndex)].Value;

    public NoteTimeDialog(string title, DateTime? due, NoteRepeat repeat)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "提醒時間：" + title;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(340, 140);
        Padding = new Padding(12);

        var start = due ?? DateTime.Today.AddDays(1).AddHours(9);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _date = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy/MM/dd ddd", Value = start, Width = 140 };
        _time = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Value = start, Width = 70 };
        _repeat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        foreach (var r in Repeats) _repeat.Items.Add(r.Label);
        _repeat.SelectedIndex = Math.Max(0, Array.FindIndex(Repeats, r => r.Value == repeat));
        grid.Controls.Add(new Label { Text = "時間", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, 0);
        grid.Controls.Add(_date, 1, 0);
        grid.Controls.Add(_time, 2, 0);
        grid.Controls.Add(new Label { Text = "重複", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, 1);
        grid.Controls.Add(_repeat, 1, 1);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "確定", DialogResult = DialogResult.OK, AutoSize = true };
        var clear = new Button { Text = "拿掉提醒", AutoSize = true, Visible = due != null };
        clear.Click += (_, _) =>
        {
            Clear = true;
            DialogResult = DialogResult.OK;
        };
        buttons.Controls.AddRange(new Control[] { cancel, ok, clear });
        Controls.Add(grid);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        ResumeLayout(true);
    }
}

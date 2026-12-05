namespace DesktopPet.App.UI;

/// <summary>自訂計時：幾分鐘、要提醒什麼。</summary>
internal sealed class TimerDialog : Form
{
    private readonly NumericUpDown _minutes;
    private readonly TextBox _label;

    public int Minutes => (int)_minutes.Value;
    public string Label => _label.Text.Trim();

    public TimerDialog(string petName)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"{petName}幫你計時";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        TopMost = true;
        ClientSize = new Size(340, 130);
        Padding = new Padding(12);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _minutes = new NumericUpDown { Minimum = 1, Maximum = 600, Value = 20, Width = 80 };
        _label = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "例如：泡麵好了、去開會" };
        grid.Controls.Add(new Label { Text = "幾分鐘", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, 0);
        grid.Controls.Add(_minutes, 1, 0);
        grid.Controls.Add(new Label { Text = "提醒什麼", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, 1);
        grid.Controls.Add(_label, 1, 1);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "開始", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        Controls.Add(grid);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        ResumeLayout(true);
    }
}

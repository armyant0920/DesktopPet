using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.UI;

/// <summary>
/// 跟著滑鼠的小提示（例如拖著寵物經過資料夾視窗時：「放開 → 住進「文件」」）。
/// 不搶焦點、滑鼠會穿透、不出現在工作列。
/// </summary>
internal sealed class HintBubble : Form
{
    private readonly Label _label;

    public HintBubble()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        BackColor = Color.FromArgb(255, 255, 248, 214);
        Padding = new Padding(1);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        TopMost = true;
        Opacity = 0.96; // 讓 WinForms 建立分層視窗（滑鼠穿透需要）
        _label = new Label
        {
            AutoSize = true,
            Padding = new Padding(8, 5, 8, 5),
            ForeColor = Color.FromArgb(255, 60, 48, 30),
            BackColor = BackColor,
            Font = new Font(SystemFonts.MessageBoxFont ?? Control.DefaultFont, FontStyle.Regular),
        };
        Controls.Add(_label);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(255, 200, 170, 100));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    /// <summary>顯示在滑鼠右下方；text = null 時隱藏。</summary>
    public void ShowAt(string? text, Point cursor)
    {
        if (text == null)
        {
            if (Visible) Hide();
            return;
        }
        if (_label.Text != text) _label.Text = text;
        var loc = new Point(cursor.X + 18, cursor.Y + 22);
        var work = Screen.FromPoint(cursor).WorkingArea;
        if (loc.X + Width > work.Right) loc.X = cursor.X - Width - 8;
        if (loc.Y + Height > work.Bottom) loc.Y = cursor.Y - Height - 8;
        if (Location != loc) Location = loc;
        if (Visible) return;
        Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }
}

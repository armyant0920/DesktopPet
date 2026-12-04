using DesktopPet.Core.Simulation;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.UI;

/// <summary>
/// 除錯用的全螢幕透明圖層：畫出平台（綠）、圖示（黃/灰=被擋住）、寵物狀態。
/// 截圖給開發者（或 AI）看，就能知道桌面圖示的位置有沒有對準。
/// </summary>
internal sealed class DebugOverlay : Form
{
    private World? _world;
    private IReadOnlyList<PetHost> _pets = Array.Empty<PetHost>();
    private string _status = "";
    private static readonly Color Key = Color.FromArgb(255, 1, 0, 1);

    /// <summary>上一次重畫花了多久（毫秒）。整個螢幕大小的圖層重畫可能很花時間。</summary>
    public double LastPaintMs { get; private set; }

    public DebugOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Key;
        TransparencyKey = Key;
        DoubleBuffered = true;
        Bounds = SystemInformation.VirtualScreen;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    public void UpdateScene(World world, IReadOnlyList<PetHost> pets, string status)
    {
        _world = world;
        _pets = pets;
        _status = status;
        if (Bounds != SystemInformation.VirtualScreen) Bounds = SystemInformation.VirtualScreen;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { PaintScene(e); }
        finally { LastPaintMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds; }
    }

    private void PaintScene(PaintEventArgs e)
    {
        var w = _world;
        if (w == null) return;
        var g = e.Graphics;
        int ox = Bounds.X, oy = Bounds.Y;
        Rectangle R(double l, double t, double r, double b) => new((int)l - ox, (int)t - oy, Math.Max(1, (int)(r - l)), Math.Max(1, (int)(b - t)));

        using var iconPen = new Pen(Color.Gold, 1);
        using var coveredPen = new Pen(Color.Gray, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        using var itemPen = new Pen(Color.FromArgb(255, 90, 90, 200), 1);
        using var platPen = new Pen(Color.Lime, 3);
        using var floorPen = new Pen(Color.DeepSkyBlue, 3);
        using var winPen = new Pen(Color.Orange, 3);
        using var framePen = new Pen(Color.FromArgb(255, 255, 160, 60), 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
        using var font = new Font("Consolas", 9f);
        using var bg = new SolidBrush(Color.FromArgb(255, 20, 20, 24));

        foreach (var icon in w.Icons)
        {
            var ir = icon.ItemRect;
            g.DrawRectangle(itemPen, R(ir.Left, ir.Top, ir.Right, ir.Bottom));
            var r = icon.ImageRect;
            g.DrawRectangle(icon.Covered ? coveredPen : iconPen, R(r.Left, r.Top, r.Right, r.Bottom));
        }
        // 資料夾視窗：虛線外框 + 名稱；可以站的頂邊、可以爬的側邊用橘色
        foreach (var win in w.Windows)
        {
            if (!win.Visible) continue;
            var f = win.Frame;
            g.DrawRectangle(framePen, R(f.Left, f.Top, f.Right, f.Bottom));
            string label = win.Title + (win.FolderPath == null ? "（虛擬資料夾）" : "");
            g.DrawString(label, font, Brushes.Orange, (float)(f.Left - ox + 6), (float)(f.Top - oy + 6));
        }
        foreach (var p in w.Platforms)
            g.DrawLine(p.Kind switch { PlatformKind.Floor => floorPen, PlatformKind.Window => winPen, _ => platPen },
                (int)p.Left - ox, (int)p.Top - oy, (int)p.Right - ox, (int)p.Top - oy);
        foreach (var wall in w.Walls)
            g.DrawLine(winPen, (int)wall.X - ox, (int)wall.Top - oy, (int)wall.X - ox, (int)wall.Bottom - oy);

        // 打字時讓路：要讓開的範圍（橘紅色虛線）
        if (w.KeepClear is { } zone)
        {
            using var zonePen = new Pen(Color.OrangeRed, 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            g.DrawRectangle(zonePen, R(zone.Left, zone.Top, zone.Right, zone.Bottom));
            g.DrawString("打字中：寵物讓開", font, Brushes.OrangeRed, (float)(zone.Left - ox + 4), (float)(zone.Top - oy + 3));
        }
        using var areaPen = new Pen(Color.MediumSpringGreen, 2);
        foreach (var h in _pets)
        {
            var pet = h.Pet;
            var br = pet.BodyRect;
            g.DrawRectangle(pet.InTheWay ? Pens.OrangeRed : Pens.Magenta, R(br.Left, br.Top, br.Right, br.Bottom));
            if (pet.ActiveArea is { } area)
            {
                // 活動範圍：寵物腳下的綠色括號
                int y = (int)pet.Pos.Y - oy + 2, l = (int)area.Min - ox, r = (int)area.Max - ox;
                g.DrawLine(areaPen, l, y, r, y);
                g.DrawLine(areaPen, l, y - 8, l, y);
                g.DrawLine(areaPen, r, y - 8, r, y);
            }
            string where = pet.Clinging ? "wall" : pet.Scripted ? "script" : pet.Grounded ? pet.Ground?.Kind.ToString() ?? "" : "air";
            string text = $"{pet.Def.Id} {pet.Brain.CurrentName ?? "-"}/{pet.Anim.Current?.Name} {where}"
                + (pet.IsResident ? $" 家:{h.Entry.Home}{(pet.AtHome() ? "" : "（不在家）")}" : "");
            var size = g.MeasureString(text, font);
            float tx = (float)(pet.Pos.X - ox - size.Width / 2), ty = (float)(pet.Pos.Y - oy + 4);
            g.FillRectangle(bg, tx - 2, ty, size.Width + 4, size.Height);
            g.DrawString(text, font, Brushes.White, tx, ty);
        }

        var lines = _status;
        var ss = g.MeasureString(lines, font);
        var primary = Screen.PrimaryScreen!.WorkingArea;
        // 放在主螢幕上方正中間，避免蓋住左上角的桌面圖示
        float sx = primary.Left - ox + (primary.Width - ss.Width) / 2, sy = primary.Top - oy + 12;
        g.FillRectangle(bg, sx - 4, sy - 4, ss.Width + 8, ss.Height + 8);
        g.DrawString(lines, font, Brushes.White, sx, sy);
    }
}

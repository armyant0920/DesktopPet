using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App.UI.Studio;

/// <summary>
/// 寵物工作室中間的即時預覽：用真正的引擎播放動畫，整數倍放大（保持像素感）。
/// 可以播單一動畫，或「輪播常用動作」。
/// </summary>
internal sealed class PreviewBox : Control
{
    /// <summary>輪播時依序播放的動作（循環動畫播幾秒；其他播完為止）。</summary>
    private static readonly (string Clip, double Seconds)[] Showreel =
    {
        ("idle", 2.5), ("walk", 3), ("jump_prep", 0), ("jump_up", 0), ("jump_fall", 0), ("land", 0),
        ("happy", 0), ("idle_look", 0), ("surprised", 0), ("dizzy", 0), ("petted", 2.5),
        ("sleep_start", 0), ("sleep", 3), ("wake", 0),
    };

    public const string ShowreelName = "";

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private PetDefinition? _def;
    private Pet? _pet;
    private PixelCanvas? _canvas;
    private Bitmap? _frame;
    private double _last;
    private string _clip = ShowreelName;
    private int _reelIndex;
    private double _clipTime;
    private double _holdUntil = -1;
    private bool _faceLeft;

    /// <summary>背景顏色；Transparent = 棋盤格（看得出半透明的地方）。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Backdrop { get; set; } = Color.FromArgb(0xE8, 0xEC, 0xF2);
    /// <summary>放大倍數；0 = 自動（塞得下的最大整數倍）。</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Zoom { get; set; }
    /// <summary>目前播放中的動畫名稱（給狀態列顯示）。</summary>
    public string? NowPlaying => _pet?.Anim.Current?.Name;

    public PreviewBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _timer.Tick += (_, _) => Step();
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FaceLeft
    {
        get => _faceLeft;
        set
        {
            _faceLeft = value;
            if (_pet != null) _pet.Facing = value ? -1 : 1;
        }
    }

    /// <summary>換成新的定義（同一隻寵物時保留目前的動作，調整參數時畫面才不會一直重來）。</summary>
    public void SetDefinition(PetDefinition? def)
    {
        if (def == null)
        {
            _def = null;
            _pet = null;
            Invalidate();
            return;
        }
        bool same = _def != null && _pet != null && _def.Id == def.Id
            && _def.Canvas.Width == def.Canvas.Width && _def.Canvas.Height == def.Canvas.Height;
        _def = def;
        if (same)
        {
            // 調參數時接著播，不要每改一次就從頭開始
            var curName = _pet!.Anim.Current?.Name;
            double time = _pet.Anim.Time;
            _pet.Reload(def);
            _pet.Facing = _faceLeft ? -1 : 1;
            if (curName != null && def.Clip(curName) is { } c)
            {
                _pet.Asleep = curName is "sleep" or "sleep_start";
                _pet.PreviewClip(c);
                _pet.Anim.Seek(time);
            }
            else StartClip();
        }
        else
        {
            var world = World.SingleScreen(100000, 1000, 40);
            _pet = new Pet(def, world, 1, 7);
            _pet.PlaceOnFloor(50000);
            _pet.Facing = _faceLeft ? -1 : 1;
            _canvas = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
            _reelIndex = 0;
            StartClip();
        }
        if (!_timer.Enabled && Visible) _timer.Start();
        Invalidate();
    }

    /// <summary>馬上放一次特效（像素編輯器的「試放一次」）。</summary>
    public void SpawnFx(string name) => _pet?.SpawnFx(name);

    /// <summary>播放某段動畫；<see cref="ShowreelName"/> = 輪播常用動作。</summary>
    public void Play(string clip)
    {
        _clip = clip;
        _reelIndex = 0;
        StartClip();
    }

    private void StartClip()
    {
        if (_pet == null || _def == null) return;
        _clipTime = 0;
        _holdUntil = -1;
        Clip? clip;
        if (_clip == ShowreelName)
        {
            // 跳過這隻寵物沒有的動作
            for (int i = 0; i < Showreel.Length; i++, _reelIndex = (_reelIndex + 1) % Showreel.Length)
                if (_def.Clip(Showreel[_reelIndex].Clip) != null) break;
            clip = _def.Clip(Showreel[_reelIndex].Clip);
        }
        else clip = _def.Clip(_clip);
        clip ??= _def.Clip("idle");
        if (clip == null) return;
        _pet.Asleep = false;
        // 走路會一直往前移動；離太遠就拉回來（畫面上看不出來，只是避免數字越來越大）
        if (Math.Abs(_pet.Pos.X - 50000) > 20000) _pet.PlaceOnFloor(50000);
        _pet.PreviewClip(clip);
        _pet.Facing = _faceLeft ? -1 : 1;
    }

    private void Step()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.05, now - _last);
        _last = now;
        if (_pet == null || _canvas == null || dt <= 0) return;
        try
        {
            _pet.Update(dt);
            _clipTime += dt;
            Advance(now);
            _canvas.Clear(0);
            _pet.Render(_canvas);
            _frame = ToBitmap(_canvas, _frame);
        }
        catch (Exception ex)
        {
            // 預覽壞掉不能讓整個程式掛掉；換回待機
            Log.Warn("預覽失敗：" + ex.Message);
            _clip = "idle";
            StartClip();
        }
        Invalidate();
    }

    /// <summary>決定什麼時候換下一段：循環動畫看秒數，其他動畫播完停一下。</summary>
    private void Advance(double now)
    {
        var anim = _pet!.Anim;
        var cur = anim.Current;
        if (_clip == ShowreelName)
        {
            var (name, seconds) = Showreel[_reelIndex];
            // 循環動畫（例如往上跳、被抓著）沒有「播完」：播一輪或指定秒數就換下一段
            var clip = _def!.Clip(name);
            if (seconds <= 0 && clip is { Loop: true }) seconds = Math.Max(0.8, clip.Length / Math.Max(0.05, clip.Rate));
            bool done = seconds > 0 ? _clipTime >= seconds
                : cur == null || cur.Name != name || anim.Finished;
            if (done)
            {
                _reelIndex = (_reelIndex + 1) % Showreel.Length;
                StartClip();
            }
            return;
        }
        if (cur != null && !cur.Loop && (anim.Finished || cur.Name != _clip))
        {
            // 單一動畫：播完停 0.6 秒再重播
            if (_holdUntil < 0) _holdUntil = now + 0.6;
            else if (now >= _holdUntil) StartClip();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && _pet != null) _timer.Start();
        else _timer.Stop();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var rc = ClientRectangle;
        if (Backdrop == Color.Transparent) PaintChecker(g, rc);
        else
        {
            using var bg = new SolidBrush(Backdrop);
            g.FillRectangle(bg, rc);
        }
        if (_frame == null || _def == null)
        {
            TextRenderer.DrawText(g, "選一隻寵物", Font, rc, SystemColors.GrayText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        int cw = _def.Canvas.Width, ch = _def.Canvas.Height;
        int auto = Math.Max(1, Math.Min((rc.Width - 16) / cw, (rc.Height - 16) / ch));
        int scale = Zoom > 0 ? Zoom : Math.Min(auto, 12);
        int w = cw * scale, h = ch * scale;
        int x = rc.Left + (rc.Width - w) / 2, y = rc.Top + (rc.Height - h) / 2;

        // 地板線（腳底的位置）
        int floorY = y + (_def.Canvas.OriginY + 1) * scale;
        bool dark = Backdrop != Color.Transparent && Backdrop.GetBrightness() < 0.4;
        using (var floor = new Pen(dark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(60, 0, 0, 0)))
            g.DrawLine(floor, rc.Left + 8, floorY, rc.Right - 8, floorY);

        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_frame, new Rectangle(x, y, w, h));
        g.PixelOffsetMode = PixelOffsetMode.Default;

        using var hint = new SolidBrush(dark ? Color.FromArgb(160, 255, 255, 255) : Color.FromArgb(140, 0, 0, 0));
        g.DrawString($"{NowPlaying}　×{scale}", Font, hint, rc.Left + 6, rc.Bottom - Font.Height - 4);
    }

    private static void PaintChecker(Graphics g, Rectangle rc)
    {
        using var a = new SolidBrush(Color.FromArgb(0xF4, 0xF4, 0xF4));
        using var b = new SolidBrush(Color.FromArgb(0xDC, 0xDC, 0xDC));
        g.FillRectangle(a, rc);
        const int s = 12;
        for (int yy = rc.Top; yy < rc.Bottom; yy += s)
            for (int xx = rc.Left + ((yy - rc.Top) / s % 2) * s; xx < rc.Right; xx += s * 2)
                g.FillRectangle(b, xx, yy, s, s);
    }

    /// <summary>PixelCanvas（ARGB）→ Bitmap；記憶體排列剛好一致，直接整塊複製。</summary>
    internal static Bitmap ToBitmap(PixelCanvas c, Bitmap? reuse)
    {
        var bmp = reuse != null && reuse.Width == c.Width && reuse.Height == c.Height
            ? reuse
            : new Bitmap(c.Width, c.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        if (!ReferenceEquals(bmp, reuse)) reuse?.Dispose();
        var data = bmp.LockBits(new Rectangle(0, 0, c.Width, c.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        try
        {
            for (int y = 0; y < c.Height; y++)
                Marshal.Copy((int[])(object)c.Pixels, y * c.Width, data.Scan0 + y * data.Stride, c.Width);
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _frame?.Dispose();
        }
        base.Dispose(disposing);
    }
}

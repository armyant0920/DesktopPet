using DesktopPet.Core.Graphics;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 逐像素透明的置頂視窗：用 UpdateLayeredWindow 把像素畫布直接送給 DWM 合成。
/// 透明（alpha = 0）的像素會讓滑鼠點擊穿透到下面的桌面。
/// 不會搶焦點、不出現在工作列與 Alt+Tab。
/// </summary>
internal class LayeredWindow : Form
{
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _bits;
    private IntPtr _oldBitmap;
    private int _dibW, _dibH;
    private ulong _lastHash;
    private int _lastX = int.MinValue, _lastY = int.MinValue, _lastW, _lastH;
    private byte _lastAlpha;
    private bool _clickThrough;

    public LayeredWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        Size = new Size(1, 1);
        Location = new Point(-32000, -32000);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
            if (_clickThrough) cp.ExStyle |= WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    /// <summary>滑鼠穿透（專注模式用）。</summary>
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough == value) return;
            _clickThrough = value;
            if (!IsHandleCreated) return;
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            ex = value ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
            SetWindowLong(Handle, GWL_EXSTYLE, ex);
        }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE:
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            case WM_DPICHANGED:
                // 視窗大小由我們自己控制，不讓 WinForms 依 DPI 自動縮放。
                m.Result = IntPtr.Zero;
                return;
        }
        base.WndProc(ref m);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    /// <summary>重新宣告置頂（被其他置頂視窗蓋過時使用）。</summary>
    public void BringToTopmost()
    {
        if (IsHandleCreated)
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>
    /// 把畫布放大 scale 倍（最近鄰）後顯示在螢幕 (x, y)。畫面沒變時只移動視窗。
    /// </summary>
    public unsafe void Present(PixelCanvas canvas, int scale, int x, int y, double opacity)
    {
        if (!IsHandleCreated) CreateHandle();
        int w = canvas.Width * scale, h = canvas.Height * scale;
        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255), 0, 255);
        ulong hash = Hash(canvas.Pixels) ^ (ulong)scale * 0x9E3779B97F4A7C15UL;

        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = AC_SRC_ALPHA };
        var dst = new POINT(x, y);

        if (hash == _lastHash && w == _lastW && h == _lastH && alpha == _lastAlpha && _bits != IntPtr.Zero)
        {
            if (x == _lastX && y == _lastY) return;
            // 只有位置變了：不重新上傳像素
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, ULW_ALPHA);
            _lastX = x; _lastY = y;
            return;
        }

        EnsureDib(w, h);
        Blit(canvas, scale, (uint*)_bits);

        var size = new SIZE(w, h);
        var src = new POINT(0, 0);
        if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA))
        {
            _lastHash = 0;
            return;
        }
        _lastHash = hash;
        _lastX = x; _lastY = y; _lastW = w; _lastH = h; _lastAlpha = alpha;
    }

    /// <summary>目前顯示的範圍（螢幕座標）。</summary>
    public Rectangle ScreenRect => new(_lastX, _lastY, _lastW, _lastH);

    private static unsafe void Blit(PixelCanvas canvas, int scale, uint* dst)
    {
        int cw = canvas.Width, ch = canvas.Height, w = cw * scale;
        var px = canvas.Pixels;
        for (int y = 0; y < ch; y++)
        {
            uint* row = dst + (long)y * scale * w;
            int si = y * cw;
            for (int x = 0; x < cw; x++)
            {
                uint p = Premultiply(px[si + x]);
                uint* d = row + x * scale;
                for (int k = 0; k < scale; k++) d[k] = p;
            }
            // 同一列放大後的其餘幾行直接複製
            long bytes = (long)w * 4;
            for (int k = 1; k < scale; k++)
                Buffer.MemoryCopy(row, row + (long)k * w, bytes, bytes);
        }
    }

    /// <summary>ARGB（非預乘）→ GDI 需要的預乘 BGRA（小端序下記憶體排列剛好一致）。</summary>
    private static uint Premultiply(uint c)
    {
        uint a = c >> 24;
        if (a == 0) return 0;
        if (a == 255) return c;
        uint r = ((c >> 16) & 0xFF) * a + 127, g = ((c >> 8) & 0xFF) * a + 127, b = (c & 0xFF) * a + 127;
        r = (r + (r >> 8)) >> 8; g = (g + (g >> 8)) >> 8; b = (b + (b >> 8)) >> 8;
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    private static ulong Hash(uint[] px)
    {
        ulong h = 14695981039346656037UL;
        foreach (uint v in px) h = (h ^ v) * 1099511628211UL;
        return h;
    }

    private void EnsureDib(int w, int h)
    {
        if (_bits != IntPtr.Zero && w == _dibW && h == _dibH) return;
        FreeDib();
        if (_memDc == IntPtr.Zero) _memDc = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFOHEADER
        {
            biSize = System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h, // 由上而下
            biPlanes = 1,
            biBitCount = 32,
        };
        _dib = CreateDIBSection(_memDc, ref bmi, 0, out _bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection 失敗");
        var old = SelectObject(_memDc, _dib);
        if (_oldBitmap == IntPtr.Zero) _oldBitmap = old;
        _dibW = w; _dibH = h;
        _lastHash = 0;
    }

    private void FreeDib()
    {
        if (_dib != IntPtr.Zero && _oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
        if (_dib != IntPtr.Zero) { DeleteObject(_dib); _dib = IntPtr.Zero; _bits = IntPtr.Zero; }
    }

    protected override void Dispose(bool disposing)
    {
        FreeDib();
        if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }
        base.Dispose(disposing);
    }
}

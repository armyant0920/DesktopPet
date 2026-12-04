using System.Globalization;

namespace DesktopPet.Core.Graphics;

/// <summary>ARGB 色彩工具（0xAARRGGBB，非預乘 alpha）。</summary>
public static class Argb
{
    public const uint Transparent = 0;

    public static uint Make(int a, int r, int g, int b)
        => (uint)((Clamp8(a) << 24) | (Clamp8(r) << 16) | (Clamp8(g) << 8) | Clamp8(b));

    public static int A(uint c) => (int)(c >> 24);
    public static int R(uint c) => (int)((c >> 16) & 0xFF);
    public static int G(uint c) => (int)((c >> 8) & 0xFF);
    public static int B(uint c) => (int)(c & 0xFF);

    private static int Clamp8(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

    /// <summary>解析 #rgb、#rrggbb、#rrggbbaa。</summary>
    public static bool TryParse(string? s, out uint color)
    {
        color = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3) s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length != 6 && s.Length != 8) return false;
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        color = s.Length == 6 ? 0xFF000000u | v : ((v & 0xFF) << 24) | (v >> 8);
        return true;
    }

    public static string ToHex(uint c)
        => A(c) == 255 ? $"#{R(c):x2}{G(c):x2}{B(c):x2}" : $"#{R(c):x2}{G(c):x2}{B(c):x2}{A(c):x2}";

    public static uint WithAlpha(uint c, double mul)
        => (c & 0x00FFFFFF) | ((uint)Math.Clamp((int)Math.Round(A(c) * mul), 0, 255) << 24);

    /// <summary>Source-over 混色（兩者皆為非預乘）。</summary>
    public static uint Over(uint dst, uint src)
    {
        int sa = A(src);
        if (sa == 255) return src;
        if (sa == 0) return dst;
        int da = A(dst);
        if (da == 0) return src;
        double s = sa / 255.0, d = da / 255.0 * (1 - s);
        double oa = s + d;
        return Make((int)Math.Round(oa * 255),
            (int)Math.Round((R(src) * s + R(dst) * d) / oa),
            (int)Math.Round((G(src) * s + G(dst) * d) / oa),
            (int)Math.Round((B(src) * s + B(dst) * d) / oa));
    }

    public static uint Lerp(uint a, uint b, double t)
        => Make((int)Math.Round(A(a) + (A(b) - A(a)) * t), (int)Math.Round(R(a) + (R(b) - R(a)) * t),
                (int)Math.Round(G(a) + (G(b) - G(a)) * t), (int)Math.Round(B(a) + (B(b) - B(a)) * t));
}

/// <summary>調色盤：單一字元 → 顏色。像素圖（Stamp）以字元記錄，畫的時候才查顏色，所以支援「調色盤循環」動畫。</summary>
public sealed class Palette
{
    private readonly uint[] _colors = new uint[128];
    private readonly bool[] _defined = new bool[128];

    public static bool IsValidKey(char c) => c > ' ' && c < 127 && c != '.';

    public uint this[char key]
    {
        get => key < 128 ? _colors[key] : 0;
        set { if (key < 128) { _colors[key] = value; _defined[key] = true; } }
    }

    public bool Has(char key) => key < 128 && _defined[key];

    public IEnumerable<char> Keys
    {
        get { for (int i = 0; i < 128; i++) if (_defined[i]) yield return (char)i; }
    }

    public Palette Clone()
    {
        var p = new Palette();
        Array.Copy(_colors, p._colors, 128);
        Array.Copy(_defined, p._defined, 128);
        return p;
    }

    public void CopyFrom(Palette other)
    {
        Array.Copy(other._colors, _colors, 128);
        Array.Copy(other._defined, _defined, 128);
    }
}

/// <summary>ARGB 畫布。</summary>
public sealed class PixelCanvas
{
    public int Width { get; }
    public int Height { get; }
    public uint[] Pixels { get; }

    public PixelCanvas(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new uint[width * height];
    }

    public void Clear(uint color = 0) => Array.Fill(Pixels, color);
    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;
    public uint Get(int x, int y) => InBounds(x, y) ? Pixels[y * Width + x] : 0;

    public void Set(int x, int y, uint c)
    {
        if (InBounds(x, y)) Pixels[y * Width + x] = c;
    }

    public void Blend(int x, int y, uint c)
    {
        if (!InBounds(x, y)) return;
        int i = y * Width + x;
        Pixels[i] = Argb.Over(Pixels[i], c);
    }

    public void FillRect(int x, int y, int w, int h, uint c, bool blend = true)
    {
        for (int yy = Math.Max(0, y); yy < Math.Min(Height, y + h); yy++)
            for (int xx = Math.Max(0, x); xx < Math.Min(Width, x + w); xx++)
                if (blend) Blend(xx, yy, c); else Pixels[yy * Width + xx] = c;
    }

    public void StrokeRect(int x, int y, int w, int h, uint c)
    {
        for (int i = 0; i < w; i++) { Blend(x + i, y, c); Blend(x + i, y + h - 1, c); }
        for (int i = 1; i < h - 1; i++) { Blend(x, y + i, c); Blend(x + w - 1, y + i, c); }
    }

    /// <summary>把另一張畫布以整數倍放大後疊上來（最近鄰，保持像素銳利）。</summary>
    public void Draw(PixelCanvas src, int dx, int dy, int scale = 1, double opacity = 1)
    {
        for (int sy = 0; sy < src.Height; sy++)
        for (int sx = 0; sx < src.Width; sx++)
        {
            uint c = src.Pixels[sy * src.Width + sx];
            if (Argb.A(c) == 0) continue;
            if (opacity < 1) c = Argb.WithAlpha(c, opacity);
            for (int oy = 0; oy < scale; oy++)
            for (int ox = 0; ox < scale; ox++)
                Blend(dx + sx * scale + ox, dy + sy * scale + oy, c);
        }
    }

    public PixelCanvas Scaled(int scale)
    {
        var c = new PixelCanvas(Width * scale, Height * scale);
        c.Draw(this, 0, 0, scale);
        return c;
    }

    public PixelCanvas Crop(int x, int y, int w, int h)
    {
        var c = new PixelCanvas(w, h);
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0; xx < w; xx++)
                c.Pixels[yy * w + xx] = Get(x + xx, y + yy);
        return c;
    }

    /// <summary>非透明像素的外框；全透明時回傳 null。</summary>
    public (int X, int Y, int W, int H)? OpaqueBounds()
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (Argb.A(Pixels[y * Width + x]) > 0)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
        return maxX < 0 ? null : (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>放進 size×size：放大用最近鄰（保持像素感），縮小用超取樣平均。</summary>
    public PixelCanvas FitSquare(int size)
    {
        int side = Math.Max(Width, Height);
        if (size >= side)
        {
            int k = size / side;
            var big = Scaled(k);
            var c = new PixelCanvas(size, size);
            c.Draw(big, (size - big.Width) / 2, (size - big.Height) / 2);
            return c;
        }
        var o = new PixelCanvas(size, size);
        const int ss = 4;
        double step = (double)side / size;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double r = 0, g = 0, b = 0, a = 0;
                for (int j = 0; j < ss; j++)
                    for (int i = 0; i < ss; i++)
                    {
                        uint p = Get((int)((x + (i + 0.5) / ss) * step), (int)((y + (j + 0.5) / ss) * step));
                        double pa = Argb.A(p) / 255.0;
                        r += Argb.R(p) * pa; g += Argb.G(p) * pa; b += Argb.B(p) * pa; a += pa;
                    }
                if (a <= 0) continue;
                o.Pixels[y * size + x] = Argb.Make((int)Math.Round(a / (ss * ss) * 255), (int)(r / a), (int)(g / a), (int)(b / a));
            }
        return o;
    }
}

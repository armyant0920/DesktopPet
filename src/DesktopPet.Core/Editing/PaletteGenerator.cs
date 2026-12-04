using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Editing;

/// <summary>
/// 一鍵配色：從一個主色（身體的中亮色，調色盤的 3）產生外框、四階光影、高光、眼睛與嘴巴。
/// 用像素畫常見的「色相偏移」：暗部往藍紫偏、亮部往黃偏，比單純調亮調暗更有生氣。
/// </summary>
public static class PaletteGenerator
{
    /// <summary>會產生的調色盤字元（依序）。</summary>
    public static readonly char[] Keys = { 'K', 'k', '1', '2', '3', '4', '5', 'E', 'W', 'M' };

    public static Dictionary<char, uint> FromBase(uint baseColor)
    {
        var (h, s, l) = ToHsl(baseColor);
        var p = new Dictionary<char, uint>();

        double l4 = Math.Min(0.97, Math.Max(l + 0.05, l + (1 - l) * 0.35));
        double l5 = Math.Min(0.985, Math.Max(l4 + 0.04, 0.92));
        p['K'] = FromHsl(Toward(h, 240, 26), s * 0.8, Math.Min(l * 0.3, 0.2));
        p['k'] = FromHsl(Toward(h, 240, 20), s * 0.75, l * 0.55);
        p['1'] = FromHsl(Toward(h, 240, 22), s * 0.85, l * 0.52);
        p['2'] = FromHsl(Toward(h, 240, 10), s * 0.95, l * 0.75);
        p['3'] = baseColor | 0xFF000000;
        p['4'] = FromHsl(Toward(h, 60, 12), Math.Min(1, s * 1.15), l4);
        p['5'] = FromHsl(Toward(h, 60, 16), Math.Min(1, s * 1.3), l5);

        // 臉要看得清楚：身體偏暗就用亮色的眼睛與嘴巴
        if (Luma(baseColor) < 0.40) // 中間偏暗（例如深紫）用深色眼睛會看不清楚
        {
            p['E'] = 0xFFFFE27A;
            p['W'] = 0xFFFFFBE0;
            p['M'] = 0xFFFFF3B0;
        }
        else
        {
            p['E'] = 0xFF141629;
            p['W'] = 0xFFFFFFFF;
            p['M'] = 0xFF7A2142;
        }
        return p;
    }

    /// <summary>隨機挑一個好看的主色（不會太灰、太暗或太亮）。</summary>
    public static uint RandomBase(Rng rng)
        => FromHsl(rng.Range(0, 360), rng.Range(0.45, 0.8), rng.Range(0.5, 0.66));

    /// <summary>相對亮度（0～1）。</summary>
    public static double Luma(uint c) => (0.2126 * Argb.R(c) + 0.7152 * Argb.G(c) + 0.0722 * Argb.B(c)) / 255.0;

    /// <summary>色相往目標轉最多 <paramref name="amount"/> 度。</summary>
    private static double Toward(double h, double target, double amount)
    {
        double diff = ((target - h) % 360 + 540) % 360 - 180;
        return ((h + Math.Clamp(diff, -amount, amount)) % 360 + 360) % 360;
    }

    public static (double H, double S, double L) ToHsl(uint c)
    {
        double r = Argb.R(c) / 255.0, g = Argb.G(c) / 255.0, b = Argb.B(c) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    public static uint FromHsl(double h, double s, double l)
    {
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        h = ((h % 360) + 360) % 360 / 360;
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1 / 6.0) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2 / 3.0) return p + (q - p) * (2 / 3.0 - t) * 6;
            return p;
        }
        int R(double v) => (int)Math.Round(v * 255);
        return Argb.Make(255, R(Hue(p, q, h + 1 / 3.0)), R(Hue(p, q, h)), R(Hue(p, q, h - 1 / 3.0)));
    }
}

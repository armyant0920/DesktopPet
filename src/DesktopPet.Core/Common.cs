namespace DesktopPet.Core;

/// <summary>2D 向量。世界座標以「螢幕實體像素」為單位，Y 軸向下。</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator /(Vec2 a, double s) => new(a.X / s, a.Y / s);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public override string ToString() => $"({X:0.#}, {Y:0.#})";
}

/// <summary>矩形（Right/Bottom 為不含的邊界）。</summary>
public readonly record struct RectD(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
    public double CenterX => (Left + Right) * 0.5;
    public double CenterY => (Top + Bottom) * 0.5;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y < Bottom;
    public bool Intersects(RectD o) => Left < o.Right && o.Left < Right && Top < o.Bottom && o.Top < Bottom;
    public static RectD FromXYWH(double x, double y, double w, double h) => new(x, y, x + w, y + h);
    public RectD Union(RectD o) => IsEmpty ? o : o.IsEmpty ? this :
        new(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));
    public RectD Inflate(double dx, double dy) => new(Left - dx, Top - dy, Right + dx, Bottom + dy);
    public override string ToString() => $"[{Left:0},{Top:0} {Width:0}x{Height:0}]";
}

/// <summary>數值範圍，JSON 可寫成單一數字或 [min, max]。</summary>
public readonly record struct Range2(double Min, double Max)
{
    public static Range2 Of(double v) => new(v, v);
    public override string ToString() => Min == Max ? $"{Min}" : $"[{Min}, {Max}]";
}

public static class MathX
{
    public static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    public static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;

    /// <summary>
    /// 夾在範圍裡；範圍是倒過來的（lo &gt; hi，例如平台比寵物窄、螢幕暫時回報 0 寬）時回傳兩者中間，不丟例外。
    /// 由平台、螢幕、寵物大小算出來的範圍一律用這個，不要用 <see cref="Math.Clamp(double, double, double)"/>。
    /// </summary>
    public static double ClampOrMiddle(double v, double lo, double hi)
        => lo > hi ? (lo + hi) * 0.5 : v < lo ? lo : v > hi ? hi : v;
    public static double Lerp(double a, double b, double t) => a + (b - a) * t;
    public static double Approach(double v, double target, double maxDelta)
        => v < target ? Math.Min(v + maxDelta, target) : Math.Max(v - maxDelta, target);
    public static double Frac(double v) => v - Math.Floor(v);
    public static double Mod(double v, double m) => m <= 0 ? 0 : v - Math.Floor(v / m) * m;
    public static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
}

/// <summary>可指定種子的亂數（模擬與預覽可重現）。</summary>
public sealed class Rng
{
    private readonly Random _r;
    public Rng(int seed) => _r = new Random(seed);
    public double Next() => _r.NextDouble();
    public double Range(double a, double b) => a + (b - a) * _r.NextDouble();
    public double Range(Range2 r) => Range(r.Min, r.Max);
    public int Int(int minInclusive, int maxExclusive) => _r.Next(minInclusive, maxExclusive);
    public bool Chance(double p) => _r.NextDouble() < p;
    public int Sign() => _r.Next(2) == 0 ? -1 : 1;

    public T? PickWeighted<T>(IReadOnlyList<T> items, Func<T, double> weight)
    {
        double total = 0;
        foreach (var it in items) total += Math.Max(0, weight(it));
        if (total <= 0) return default;
        double r = _r.NextDouble() * total;
        foreach (var it in items)
        {
            double w = Math.Max(0, weight(it));
            if (r < w) return it;
            r -= w;
        }
        return items[^1];
    }
}

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 用視窗的前後順序算出每個視窗哪些邊沒被擋住（模擬桌面與測試用；
/// Windows 程式改用「問系統這一點最上面是誰」的方式，連透明視窗也能正確判斷）。
/// </summary>
public static class WindowGeometry
{
    /// <param name="topFirst">由上（最前面）到下排好的視窗。</param>
    public static void Expose(IReadOnlyList<WindowSurface> topFirst)
    {
        for (int i = 0; i < topFirst.Count; i++)
        {
            var w = topFirst[i];
            var f = w.Frame;
            var above = topFirst.Take(i).Where(o => o.Visible).Select(o => o.Frame).ToList();
            double topY = f.Top + 1, leftX = f.Left + 1, rightX = f.Right - 1;
            w.TopExposed = Subtract(0, f.Width, above.Where(o => o.Top <= topY && topY < o.Bottom).Select(o => (o.Left - f.Left, o.Right - f.Left)));
            w.LeftExposed = Subtract(0, f.Height, above.Where(o => o.Left <= leftX && leftX < o.Right).Select(o => (o.Top - f.Top, o.Bottom - f.Top)));
            w.RightExposed = Subtract(0, f.Height, above.Where(o => o.Left <= rightX && rightX < o.Right).Select(o => (o.Top - f.Top, o.Bottom - f.Top)));
        }
    }

    /// <summary>[from, to] 扣掉一些區段後剩下的部分。</summary>
    public static List<(double From, double To)> Subtract(double from, double to, IEnumerable<(double From, double To)> cuts)
    {
        var result = new List<(double, double)> { (from, to) };
        foreach (var (a, b) in cuts)
        {
            var next = new List<(double, double)>();
            foreach (var (x, y) in result)
            {
                if (b <= x || a >= y) { next.Add((x, y)); continue; }
                if (a > x) next.Add((x, a));
                if (b < y) next.Add((b, y));
            }
            result = next;
        }
        return result;
    }

    /// <summary>由一串取樣點（true = 露出）組成區段；給 Windows 程式把逐點檢查的結果變成區段。</summary>
    public static List<(double From, double To)> FromSamples(IReadOnlyList<double> positions, IReadOnlyList<bool> exposed, double length)
    {
        var list = new List<(double, double)>();
        int n = positions.Count;
        int i = 0;
        while (i < n)
        {
            if (!exposed[i]) { i++; continue; }
            int j = i;
            while (j + 1 < n && exposed[j + 1]) j++;
            // 區段延伸到相鄰（被擋住的）取樣點的一半
            double a = i == 0 ? 0 : (positions[i - 1] + positions[i]) / 2;
            double b = j == n - 1 ? length : (positions[j] + positions[j + 1]) / 2;
            list.Add((a, b));
            i = j + 1;
        }
        return list;
    }
}

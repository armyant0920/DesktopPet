namespace DesktopPet.Core.Graphics;

/// <summary>
/// 小型像素圖（眼睛、嘴巴、配件、特效…）。內容以「調色盤字元」儲存，'.' 或空白代表透明。
/// Pivot 是對齊點：把 Stamp 畫在 (x, y) 時，Pivot 會落在 (x, y)。
/// </summary>
public sealed class Stamp
{
    public string Name { get; }
    public int Width { get; }
    public int Height { get; }
    public char[] Keys { get; }
    public int PivotX { get; }
    public int PivotY { get; }

    public Stamp(string name, int width, int height, char[] keys, int pivotX, int pivotY)
    {
        Name = name;
        Width = width;
        Height = height;
        Keys = keys;
        PivotX = pivotX;
        PivotY = pivotY;
    }

    public static bool IsTransparent(char c) => c == '.' || c == ' ';

    /// <summary>由文字列建立。各列長度可不同，短的部分視為透明。</summary>
    public static Stamp FromRows(string name, IReadOnlyList<string> rows, int? pivotX = null, int? pivotY = null)
    {
        int h = rows.Count;
        int w = rows.Count == 0 ? 0 : rows.Max(r => r.Length);
        var keys = new char[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                keys[y * w + x] = x < rows[y].Length ? rows[y][x] : '.';
        return new Stamp(name, w, h, keys, pivotX ?? w / 2, pivotY ?? h / 2);
    }

    public char At(int x, int y) => Keys[y * Width + x];

    /// <param name="clip">回傳 false 的位置不畫（例如只畫在身體範圍內）。</param>
    public void Draw(PixelCanvas canvas, Palette palette, int x, int y, bool flipX = false,
        double alpha = 1, Func<int, int, bool>? clip = null, char? recolor = null)
    {
        int ox = x - (flipX ? Width - 1 - PivotX : PivotX);
        int oy = y - PivotY;
        for (int sy = 0; sy < Height; sy++)
        for (int sx = 0; sx < Width; sx++)
        {
            char k = Keys[sy * Width + sx];
            if (IsTransparent(k)) continue;
            int px = ox + (flipX ? Width - 1 - sx : sx);
            int py = oy + sy;
            if (!canvas.InBounds(px, py)) continue;
            if (clip != null && !clip(px, py)) continue;
            uint c = palette[recolor ?? k];
            if (alpha < 1) c = Argb.WithAlpha(c, alpha);
            canvas.Blend(px, py, c);
        }
    }
}

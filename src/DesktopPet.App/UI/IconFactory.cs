using System.Runtime.InteropServices;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App.UI;

/// <summary>用寵物本身的像素畫產生系統匣圖示與選單小圖。</summary>
internal static class IconFactory
{
    /// <summary>渲染寵物 idle 的一格，裁掉透明邊，縮放到 size×size（放大保持像素感）。</summary>
    public static Bitmap Render(PetDefinition def, int size, double time = 0.5)
    {
        var world = World.SingleScreen(400, 300, 0);
        var pet = new Pet(def, world, 1, 1);
        pet.PlaceOnFloor(200);
        if (def.Clip("idle") is { } idle) pet.PreviewClip(idle);
        for (double t = 0; t < time; t += 1 / 30.0) pet.Update(1 / 30.0);
        var frame = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
        pet.Render(frame);

        var b = frame.OpaqueBounds() ?? (0, 0, frame.Width, frame.Height);
        int side = Math.Max(b.W, b.H) + 2;
        var square = new PixelCanvas(side, side);
        square.Draw(frame.Crop(b.X, b.Y, b.W, b.H), (side - b.W) / 2, side - b.H - 1);
        var fit = square.FitSquare(size);

        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, size, size), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        try
        {
            for (int y = 0; y < size; y++)
                Marshal.Copy((int[])(object)fit.Pixels, y * size, data.Scan0 + y * data.Stride, size);
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }

    public static Icon ToIcon(Bitmap bmp)
    {
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);
}

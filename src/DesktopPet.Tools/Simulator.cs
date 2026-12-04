using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Tools;

/// <summary>在模擬的桌面（假圖示、工作列、可選的假滑鼠）上跑真正的寵物 AI 與物理。</summary>
public static class Simulator
{
    public sealed class Options
    {
        public int Width = 960, Height = 540, Scale = 2, Icons = 10, Seed = 7;
        /// <summary>假的資料夾視窗數量（0～3）。</summary>
        public int Windows;
        public double Seconds = 20, Fps = 15;
        public bool Cursor, Trace;
        /// <summary>第一隻寵物住在第一個視窗裡。</summary>
        public bool Home;
        /// <summary>模擬使用者移動、縮放、最小化視窗。</summary>
        public bool MoveWindows;
    }

    public sealed record Result(List<PixelCanvas> Frames, PixelCanvas Snapshots, List<string> Log);

    public static World MakeWorld(int w, int h, int icons, int seed, double scale, int windows = 0) => TestDesktop.MakeWorld(w, h, icons, seed, scale, windows);

    public static Result Run(List<PetDefinition> defs, Options o)
    {
        var world = MakeWorld(o.Width, o.Height, o.Icons, o.Seed, o.Scale, o.Windows);
        var mover = o.MoveWindows ? new TestDesktop.WindowMover(world, o.Seed) : null;
        var rng = new Rng(o.Seed);
        var pets = new List<Pet>();
        for (int i = 0; i < defs.Count; i++)
        {
            var p = new Pet(defs[i], world, o.Scale, o.Seed * 100 + i);
            p.PlaceOnFloor(o.Width * (0.2 + 0.7 * (i + 0.5) / defs.Count));
            pets.Add(p);
        }
        if (o.Home && pets.Count > 0 && world.Windows.Count > 0)
            pets[0].HomeKey = world.Windows[Math.Min(1, world.Windows.Count - 1)].FolderKey;

        var log = new List<string>();
        var last = pets.Select(_ => "").ToArray();
        var frames = new List<PixelCanvas>();
        var snaps = new List<PixelCanvas>();
        const double simDt = 1.0 / 30;
        int stepsPerFrame = Math.Max(1, (int)Math.Round(30 / o.Fps));
        int total = (int)(o.Seconds * 30);
        int snapEvery = Math.Max(1, total / 8);
        var canvas = new PixelCanvas(defs.Max(d => d.Canvas.Width), defs.Max(d => d.Canvas.Height));
        bool clicked = false;

        for (int step = 0; step < total; step++)
        {
            double t = step * simDt;
            if (o.Cursor) DriveCursor(world, pets, t, ref clicked);
            mover?.Update(simDt);
            foreach (var p in pets) p.Update(simDt);

            for (int i = 0; i < pets.Count; i++)
            {
                var p = pets[i];
                string state = $"{p.Brain.CurrentName ?? "-"}/{p.Anim.Current?.Name}";
                if (state != last[i])
                {
                    if (o.Trace) log.Add($"{t,6:0.00}s {p.Def.Id,-7} {state,-28} pos={p.Pos} {(p.Grounded ? p.Ground?.Kind.ToString() : p.Clinging ? "Wall" : p.Scripted ? "Script" : "air")}{(p.IsResident ? (p.AtHome() ? " 在家" : " 不在家") : "")}");
                    last[i] = state;
                }
            }

            if (step % stepsPerFrame == 0 || step % snapEvery == 0)
            {
                var scene = DrawScene(world, pets, canvas, o);
                if (step % stepsPerFrame == 0) frames.Add(scene);
                if (step % snapEvery == 0 && snaps.Count < 8) snaps.Add(scene);
            }
        }

        // 快照：2 欄 × 4 列，縮小一半
        int sw = o.Width / 2, sh = o.Height / 2;
        var sheet = new PixelCanvas(sw * 2 + 6, (sh + 3) * 4 + 3);
        sheet.Clear(0xFF1E2228);
        for (int i = 0; i < snaps.Count; i++)
        {
            var small = Previewer.Downscale(snaps[i], 2);
            int x = 2 + (i % 2) * (sw + 2), y = 2 + (i / 2) * (sh + 3);
            sheet.Draw(small, x, y);
        }
        log.Insert(0, $"模擬 {o.Seconds} 秒，{pets.Count} 隻寵物，{world.Platforms.Count} 個平台");
        return new Result(frames, sheet, log);
    }

    private static void DriveCursor(World world, List<Pet> pets, double t, ref bool clicked)
    {
        world.CursorKnown = true;
        world.MouseButtonDown = false;
        var target = pets[0];
        if (t > 5 && t < 8)
        {
            // 在第一隻寵物身上來回摸摸
            var r = target.BodyRect;
            world.Cursor = new Vec2(r.CenterX + Math.Sin(t * 14) * r.Width * 0.3, r.CenterY);
        }
        else if (t > 11 && !clicked)
        {
            clicked = true;
            var r = target.BodyRect;
            world.Cursor = new Vec2(r.CenterX, r.CenterY);
            target.Click();
        }
        else
        {
            var b = world.Bounds;
            world.Cursor = new Vec2(b.CenterX + Math.Sin(t * 0.7) * b.Width * 0.35, b.Bottom - 120 + Math.Sin(t * 1.3) * 60);
        }
    }

    private static PixelCanvas DrawScene(World world, List<Pet> pets, PixelCanvas petCanvas, Options o)
    {
        var c = new PixelCanvas(o.Width, o.Height);
        for (int y = 0; y < o.Height; y++)
        {
            uint col = Argb.Lerp(0xFF3A6EA5, 0xFF7FB0D8, y / (double)o.Height);
            for (int x = 0; x < o.Width; x++) c.Pixels[y * o.Width + x] = col;
        }
        c.FillRect(0, o.Height - TestDesktop.Taskbar, o.Width, TestDesktop.Taskbar, 0xFF20242B, blend: false);
        foreach (var icon in world.Icons)
        {
            var r = icon.ImageRect;
            c.FillRect((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height, 0xFFF2D27A, blend: false);
            c.StrokeRect((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height, 0xFF8A6A1C);
            c.FillRect((int)r.Left + 3, (int)(r.Bottom + 4), (int)r.Width - 6, 4, 0xC0FFFFFF);
        }
        // 視窗：由後往前畫
        for (int i = world.Windows.Count - 1; i >= 0; i--)
        {
            var w = world.Windows[i];
            if (!w.Visible) continue;
            var f = w.Frame;
            int x = (int)f.Left, y = (int)f.Top, ww = (int)f.Width, hh = (int)f.Height;
            c.FillRect(x, y, ww, hh, 0xFFF7F8FA, blend: false);
            c.FillRect(x, y, ww, 22, 0xFFE3E7EE, blend: false);
            c.StrokeRect(x, y, ww, hh, 0xFF8C96A8);
            c.FillRect(x + 8, y + 8, Math.Min(60, ww - 16), 6, 0xFF7A8396, blend: false);
            for (int k = 0; k < 6; k++)
            {
                int ix = x + 14 + (k % 3) * 44, iy = y + 34 + (k / 3) * 46;
                if (ix + 30 > x + ww || iy + 30 > y + hh) continue;
                c.FillRect(ix, iy, 26, 22, k % 2 == 0 ? 0xFFF2D27A : 0xFF9CC3EE, blend: false);
                c.FillRect(ix - 2, iy + 26, 30, 3, 0xFFB8BFCC, blend: false);
            }
        }
        foreach (var p in pets)
        {
            p.Render(petCanvas);
            var (ox, oy) = p.CanvasOrigin;
            c.Draw(petCanvas, ox, oy, (int)p.Scale);
        }
        if (world.CursorKnown)
        {
            int cx = (int)world.Cursor.X, cy = (int)world.Cursor.Y;
            for (int i = 0; i < 10; i++)
                for (int j = 0; j <= i / 2; j++) { c.Set(cx + j, cy + i, 0xFFFFFFFF); }
            c.Set(cx, cy, 0xFF000000);
        }
        return c;
    }

    /// <summary>快速壓力測試：隨機點擊、拖曳、丟擲，確認不會當掉或跑出畫面。</summary>
    public static void SmokeTest(PetDefinition def, double seconds) => TestDesktop.SmokeTest(def, seconds);
}

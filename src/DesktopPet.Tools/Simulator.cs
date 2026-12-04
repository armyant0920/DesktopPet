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
        public double Seconds = 20, Fps = 15;
        public bool Cursor, Trace;
    }

    public sealed record Result(List<PixelCanvas> Frames, PixelCanvas Snapshots, List<string> Log);

    private const int Taskbar = 36;

    public static World MakeWorld(int w, int h, int icons, int seed, double scale)
    {
        var world = World.SingleScreen(w, h, Taskbar);
        var rng = new Rng(seed);
        var list = new List<DesktopIcon>();
        double cellW = 40 * scale, cellH = 48 * scale, img = 24 * scale;
        // 左上角的一欄圖示（Windows 預設排列方式）
        int perCol = (int)((h - Taskbar - 10) / cellH);
        for (int i = 0; i < icons; i++)
        {
            int col = i / Math.Max(1, perCol), row = i % Math.Max(1, perCol);
            double x = 6 + col * cellW, y = 6 + row * cellH;
            list.Add(MakeIcon($"icon{i}", x, y, cellW, cellH, img));
        }
        // 右下角散落幾個（測試障礙物與跳躍）
        double floor = h - Taskbar;
        int extra = Math.Max(1, icons / 4);
        for (int i = 0; i < extra; i++)
        {
            double x = w * rng.Range(0.45, 0.9);
            double y = floor - cellH * rng.Range(0.62, 2.2);
            list.Add(MakeIcon($"file{i}", x, y, cellW, cellH, img));
        }
        world.SetIcons(list);
        return world;
    }

    private static DesktopIcon MakeIcon(string name, double x, double y, double cw, double ch, double img)
        => new()
        {
            Name = name,
            ItemRect = RectD.FromXYWH(x, y, cw, ch),
            ImageRect = RectD.FromXYWH(x + (cw - img) / 2, y + img * 0.12, img, img),
        };

    public static Result Run(List<PetDefinition> defs, Options o)
    {
        var world = MakeWorld(o.Width, o.Height, o.Icons, o.Seed, o.Scale);
        var rng = new Rng(o.Seed);
        var pets = new List<Pet>();
        for (int i = 0; i < defs.Count; i++)
        {
            var p = new Pet(defs[i], world, o.Scale, o.Seed * 100 + i);
            p.PlaceOnFloor(o.Width * (0.2 + 0.7 * (i + 0.5) / defs.Count));
            pets.Add(p);
        }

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
            foreach (var p in pets) p.Update(simDt);

            for (int i = 0; i < pets.Count; i++)
            {
                var p = pets[i];
                string state = $"{p.Brain.CurrentName ?? "-"}/{p.Anim.Current?.Name}";
                if (state != last[i])
                {
                    if (o.Trace) log.Add($"{t,6:0.00}s {p.Def.Id,-7} {state,-28} pos={p.Pos} {(p.Grounded ? p.Ground?.Kind.ToString() : "air")}");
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
        c.FillRect(0, o.Height - Taskbar, o.Width, Taskbar, 0xFF20242B, blend: false);
        foreach (var icon in world.Icons)
        {
            var r = icon.ImageRect;
            c.FillRect((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height, 0xFFF2D27A, blend: false);
            c.StrokeRect((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height, 0xFF8A6A1C);
            c.FillRect((int)r.Left + 3, (int)(r.Bottom + 4), (int)r.Width - 6, 4, 0xC0FFFFFF);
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
    public static void SmokeTest(PetDefinition def, double seconds)
    {
        var world = MakeWorld(1280, 720, 12, 3, 2);
        var pet = new Pet(def, world, 2, 11);
        pet.PlaceOnFloor(640);
        var rng = new Rng(5);
        const double dt = 1.0 / 30;
        for (double t = 0; t < seconds; t += dt)
        {
            world.CursorKnown = true;
            world.Cursor = new Vec2(640 + Math.Sin(t) * 500, 600 + Math.Cos(t * 0.7) * 100);
            if (rng.Chance(0.004)) pet.Click();
            if (rng.Chance(0.002))
            {
                pet.BeginDrag(new Vec2(rng.Range(100, 1100), rng.Range(100, 500)));
                for (int i = 0; i < 10; i++) { pet.DragTo(new Vec2(rng.Range(100, 1100), rng.Range(100, 500))); pet.Update(dt); }
                pet.EndDrag(new Vec2(rng.Range(-1500, 1500), rng.Range(-1500, 500)));
            }
            if (rng.Chance(0.001)) pet.ForcedSleep = !pet.ForcedSleep;
            pet.Update(dt);
            if (!MathX.IsFinite(pet.Pos.X) || !MathX.IsFinite(pet.Pos.Y))
                throw new InvalidOperationException($"位置變成 NaN（t={t:0.0}s）");
            var b = world.Bounds;
            if (pet.Pos.X < b.Left - 1 || pet.Pos.X > b.Right + 1 || pet.Pos.Y > b.Bottom + 1)
                throw new InvalidOperationException($"跑出畫面 {pet.Pos}（t={t:0.0}s，{pet}）");
        }
    }
}

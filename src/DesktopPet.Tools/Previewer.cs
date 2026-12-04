using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Tools;

/// <summary>把動畫算成圖片（逐格、總覽、排排站）。</summary>
public static class Previewer
{
    public static List<PixelCanvas> RenderClip(PetDefinition def, string clipName, double fps, int seed = 1, double? seconds = null)
    {
        var clip = def.Clip(clipName) ?? throw new ToolException($"{def.Id} 沒有動畫「{clipName}」");
        var world = World.SingleScreen(100000, 1000, 40);
        var pet = new Pet(def, world, 1, seed);
        pet.PlaceOnFloor(50000);
        pet.PreviewClip(clip);
        double dt = 1 / fps;
        if (clip.Loop)
        {
            // 先跑一輪讓彈簧、配件、粒子進入穩定狀態
            for (double t = 0; t < clip.Length - 1e-6; t += dt) pet.Update(dt);
            pet.PreviewClip(clip);
        }
        double duration = seconds ?? (clip.Loop ? clip.Length : clip.Length + 0.35);
        int n = Math.Max(1, (int)Math.Round(duration * fps));
        var frames = new List<PixelCanvas>(n);
        for (int i = 0; i < n; i++)
        {
            var c = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
            pet.Render(c);
            frames.Add(c);
            pet.Update(dt);
        }
        return frames;
    }

    public static PixelCanvas Compose(PixelCanvas frame, int scale, uint bg)
    {
        var c = new PixelCanvas(frame.Width * scale, frame.Height * scale);
        c.Clear(bg);
        c.Draw(frame, 0, 0, scale);
        return c;
    }

    public static PixelCanvas Strip(List<PixelCanvas> frames, int scale, uint bg, int step = 1)
    {
        var picked = frames.Where((_, i) => i % step == 0).ToList();
        int fw = frames[0].Width * scale, fh = frames[0].Height * scale;
        const int gap = 2, label = 9;
        var c = new PixelCanvas(picked.Count * (fw + gap) + gap, fh + label + gap);
        c.Clear(0xFF2B2F36);
        for (int i = 0; i < picked.Count; i++)
        {
            int x = gap + i * (fw + gap);
            c.FillRect(x, label, fw, fh, bg, blend: false);
            c.Draw(picked[i], x, label, scale);
            MiniFont.Draw(c, (i * step).ToString(), x + 1, 2, 0xFFB8C0CC);
        }
        return c;
    }

    public static PixelCanvas Sheet(PetDefinition def, int scale, uint bg, double fps, int maxFrames)
    {
        var rows = new List<(string Name, List<PixelCanvas> Frames)>();
        foreach (var clip in def.Animations.Values.OrderBy(c => ClipOrder(c.Name)).ThenBy(c => c.Name, StringComparer.Ordinal))
        {
            var frames = RenderClip(def, clip.Name, fps);
            if (frames.Count > maxFrames)
            {
                double step = frames.Count / (double)maxFrames;
                frames = Enumerable.Range(0, maxFrames).Select(i => frames[(int)(i * step)]).ToList();
            }
            rows.Add((clip.Name, frames));
        }
        int fw = def.Canvas.Width * scale, fh = def.Canvas.Height * scale;
        const int gap = 2;
        int labelW = MiniFont.Measure("WWWWWWWWWWWW", 2) + 6;
        int cols = rows.Max(r => r.Frames.Count);
        var c = new PixelCanvas(labelW + cols * (fw + gap) + gap, 14 + rows.Count * (fh + gap) + gap);
        c.Clear(0xFF2B2F36);
        MiniFont.Draw(c, $"{def.Id}  {def.Animations.Count} CLIPS", 4, 3, 0xFFFFFFFF, 2);
        for (int r = 0; r < rows.Count; r++)
        {
            int y = 14 + gap + r * (fh + gap);
            MiniFont.Draw(c, rows[r].Name, 4, y + fh / 2 - 5, 0xFFE0E6EE, 2);
            for (int i = 0; i < rows[r].Frames.Count; i++)
            {
                int x = labelW + gap + i * (fw + gap);
                c.FillRect(x, y, fw, fh, bg, blend: false);
                c.Draw(rows[r].Frames[i], x, y, scale);
            }
        }
        return c;
    }

    private static int ClipOrder(string n) => n switch
    {
        "idle" => 0, "walk" => 1, "turn" => 2, "jump_prep" => 3, "jump_charge" => 4, "jump_up" => 5, "jump_fall" => 6,
        "land" => 7, "fall" => 8, "drag" => 9, "sleep_start" => 10, "sleep" => 11, "wake" => 12, _ => 20,
    };

    public static PixelCanvas Lineup(List<PetDefinition> pets, string anim, int scale, uint bg, double time)
    {
        var frames = pets.Select(p =>
        {
            var name = p.Clip(anim) != null ? anim : "idle";
            var all = RenderClip(p, name, 30, 3, Math.Max(time + 0.05, 0.1));
            return all[Math.Min(all.Count - 1, (int)(time * 30))];
        }).ToList();
        return LineupFrame(pets, frames, scale, bg);
    }

    public static List<PixelCanvas> LineupAnimated(List<PetDefinition> pets, string anim, int scale, uint bg, double seconds)
    {
        var per = pets.Select(p => RenderClip(p, p.Clip(anim) != null ? anim : "idle", 20, 3, seconds)).ToList();
        int n = per.Min(f => f.Count);
        return Enumerable.Range(0, n).Select(i => LineupFrame(pets, per.Select(f => f[i]).ToList(), scale, bg)).ToList();
    }

    private static PixelCanvas LineupFrame(List<PetDefinition> pets, List<PixelCanvas> frames, int scale, uint bg)
    {
        int fw = pets.Max(p => p.Canvas.Width) * scale, fh = pets.Max(p => p.Canvas.Height) * scale;
        var c = new PixelCanvas(pets.Count * fw, fh + 14);
        c.Clear(bg);
        for (int i = 0; i < pets.Count; i++)
        {
            c.Draw(frames[i], i * fw, 0, scale);
            var label = pets[i].Id;
            MiniFont.Draw(c, label, i * fw + (fw - MiniFont.Measure(label, 2)) / 2, fh + 2, 0xFF4A5563, 2);
        }
        return c;
    }

    /// <summary>方框平均縮小（給快照用）。</summary>
    public static PixelCanvas Downscale(PixelCanvas src, int factor)
    {
        var c = new PixelCanvas(src.Width / factor, src.Height / factor);
        for (int y = 0; y < c.Height; y++)
            for (int x = 0; x < c.Width; x++)
            {
                int r = 0, g = 0, b = 0, a = 0;
                for (int yy = 0; yy < factor; yy++)
                    for (int xx = 0; xx < factor; xx++)
                    {
                        uint p = src.Pixels[(y * factor + yy) * src.Width + x * factor + xx];
                        r += Argb.R(p); g += Argb.G(p); b += Argb.B(p); a += Argb.A(p);
                    }
                int n = factor * factor;
                c.Pixels[y * c.Width + x] = Argb.Make(a / n, r / n, g / n, b / n);
            }
        return c;
    }

    /// <summary>圖示用的單張畫面：idle 的一格，裁掉透明邊後補成正方形。</summary>
    public static PixelCanvas IconArt(PetDefinition def)
    {
        var frame = RenderClip(def, def.Clip("idle") != null ? "idle" : def.Animations.Keys.First(), 30, 1, 0.5)[^1];
        var b = frame.OpaqueBounds() ?? (0, 0, frame.Width, frame.Height);
        int side = Math.Max(b.W, b.H) + 2;
        var c = new PixelCanvas(side, side);
        c.Draw(frame.Crop(b.X, b.Y, b.W, b.H), (side - b.W) / 2, side - b.H - 1);
        return c;
    }
}

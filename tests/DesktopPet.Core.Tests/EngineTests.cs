using DesktopPet.Core.Animation;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Tests;

public class AnimationTests
{
    private static Track Num(string ch, params (double T, double V, Ease E)[] keys)
        => new(ch, false, keys.Select(k => new Keyframe { T = k.T, Num = k.V, Ease = k.E }).ToArray());

    [Fact]
    public void TrackInterpolatesWithEasing()
    {
        var t = Num("x", (0, 0, Ease.Linear), (1, 10, Ease.Linear), (2, 10, Ease.Step), (3, 0, Ease.Step));
        Assert.Equal(0, t.SampleNum(-1));
        Assert.Equal(5, t.SampleNum(0.5), 6);
        Assert.Equal(10, t.SampleNum(2.99));
        Assert.Equal(0, t.SampleNum(3));
        Assert.Equal(0, t.SampleNum(99));
    }

    [Fact]
    public void EventsFireOncePerLoopAndNextChains()
    {
        var a = new Clip { Name = "a", Length = 1, Loop = true, Events = new[] { new ClipEvent { T = 0.5, Fx = "puff" } } };
        var b = new Clip { Name = "b", Length = 0.5, Next = "c" };
        var c = new Clip { Name = "c", Length = 1, Loop = true };
        var clips = new Dictionary<string, Clip> { ["a"] = a, ["b"] = b, ["c"] = c };
        var player = new AnimationPlayer { Resolver = n => clips.GetValueOrDefault(n) };

        int fired = 0;
        player.Play(a);
        for (int i = 0; i < 300; i++) player.Update(0.01, e => fired++);
        Assert.Equal(3, fired);

        player.Play(b);
        player.Update(0.6, null);
        Assert.Equal("c", player.Current!.Name);
        Assert.Equal(0.1, player.Time, 6);
    }

    [Fact]
    public void FpsQuantizesSampleTime()
    {
        var clip = new Clip { Name = "q", Length = 1, Loop = true, Fps = 4 };
        var p = new AnimationPlayer();
        p.Play(clip);
        p.Update(0.3, null);
        Assert.Equal(0.25, p.SampleTime, 6);
    }
}

public class WorldTests
{
    private static DesktopIcon Icon(double x, double y, bool covered = false)
        => new() { ItemRect = RectD.FromXYWH(x - 14, y - 4, 76, 76), ImageRect = RectD.FromXYWH(x, y, 48, 48), Covered = covered };

    [Fact]
    public void AdjacentIconsInARowMergeIntoOnePlatform()
    {
        var w = World.SingleScreen(1920, 1080, 40);
        w.SetIcons(new[] { Icon(100, 100), Icon(176, 100), Icon(600, 100), Icon(100, 300, covered: true) });
        var icons = w.Platforms.Where(p => p.Kind == PlatformKind.Icon).ToList();
        Assert.Equal(2, icons.Count);
        Assert.True(icons[0].Width > 100);
        Assert.Equal(1040, w.Platforms.Single(p => p.Kind == PlatformKind.Floor).Top);
    }

    [Fact]
    public void LandingFindsFirstPlatformCrossed()
    {
        var w = World.SingleScreen(1920, 1080, 40);
        w.SetIcons(new[] { Icon(100, 500) });
        Assert.Equal(500, w.FindLanding(124, 400, 600)!.Top);
        Assert.Equal(1040, w.FindLanding(124, 510, 2000)!.Top);
        Assert.Null(w.FindLanding(124, 400, 450));
    }

    [Fact]
    public void IconsCanBeDisabledAsPlatforms()
    {
        var w = World.SingleScreen(1920, 1080, 40);
        w.IconsArePlatforms = false;
        w.SetIcons(new[] { Icon(100, 500) });
        Assert.Single(w.Platforms);
        Assert.Empty(w.Obstacles);
    }

    [Fact]
    public void JumpSolverHitsTarget()
    {
        var from = new Vec2(100, 1000);
        var to = new Vec2(300, 700);
        double g = 1800;
        var v = JumpTo.Solve(from, to, g, 30);
        Assert.NotNull(v);
        // 用解出來的初速做彈道模擬，應該經過目標附近
        var p = from;
        var vel = v!.Value;
        double best = double.MaxValue;
        for (int i = 0; i < 2000; i++)
        {
            vel = vel with { Y = vel.Y + g * 0.001 };
            p = new Vec2(p.X + vel.X * 0.001, p.Y + vel.Y * 0.001);
            best = Math.Min(best, Math.Abs(p.X - to.X) + Math.Abs(p.Y - to.Y));
        }
        Assert.True(best < 4, $"誤差 {best}");
    }
}

public class ImageTests
{
    [Fact]
    public void PngAndGifHaveValidHeaders()
    {
        var c = new PixelCanvas(8, 8);
        c.FillRect(2, 2, 4, 4, 0xFFFF0000);
        var png = PngWriter.Encode(c);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, png[..4]);
        var gif = GifWriter.Encode(new[] { c, c }, new[] { 10 });
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(gif, 0, 6));
    }

    [Fact]
    public void StampsDrawWithPaletteAndFlip()
    {
        var pal = new Palette();
        pal['a'] = 0xFF112233;
        // 鏡射是以 pivot 為軸：pivot 在中間那格
        var s = Stamp.FromRows("t", new[] { "a..", "..." }, 1, 0);
        var c = new PixelCanvas(5, 3);
        s.Draw(c, pal, 2, 1, flipX: false);
        Assert.Equal(0xFF112233u, c.Get(1, 1));
        c.Clear();
        s.Draw(c, pal, 2, 1, flipX: true);
        Assert.Equal(0u, c.Get(1, 1));
        Assert.Equal(0xFF112233u, c.Get(3, 1));
    }

    [Fact]
    public void FitSquareKeepsPixelArtCrispWhenUpscaling()
    {
        var c = new PixelCanvas(4, 4);
        c.Set(0, 0, 0xFFFFFFFF);
        var big = c.FitSquare(16);
        Assert.Equal(0xFFFFFFFFu, big.Get(3, 3));
        Assert.Equal(0u, big.Get(4, 4));
        var small = new PixelCanvas(32, 32);
        small.FillRect(0, 0, 32, 32, 0xFF808080);
        Assert.Equal(0xFF808080u, small.FitSquare(16).Get(8, 8));
    }
}

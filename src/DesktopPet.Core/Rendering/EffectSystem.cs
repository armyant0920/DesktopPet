using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Rendering;

/// <summary>粒子特效（灰塵、Zzz、愛心、火星、雪花…）。</summary>
public sealed class EffectSystem
{
    private sealed class Particle
    {
        public EffectDef Def = null!;
        public double X, Y, Vx, Vy, Age, Life, Phase;
        public bool Flip;
    }

    private readonly List<Particle> _ps = new();
    private readonly Rng _rng;
    public int Count => _ps.Count;
    public int MaxParticles { get; set; } = 64;

    public EffectSystem(int seed) => _rng = new Rng(seed);

    public void Clear() => _ps.Clear();

    /// <summary>產生特效。anchor 為畫布座標；facing = 1 向右、-1 向左。</summary>
    public void Spawn(EffectDef fx, (double X, double Y) anchor, int facing, Vec2 worldArt)
    {
        for (int n = 0; n < Math.Max(1, fx.Count); n++)
        {
            int copies = fx.Mirror ? 2 : 1;
            double ox = fx.OffsetX + _rng.Range(-fx.SpreadX, fx.SpreadX);
            double oy = fx.OffsetY + _rng.Range(-fx.SpreadY, fx.SpreadY);
            double vx = fx.VelX + _rng.Range(-fx.VelSpreadX, fx.VelSpreadX);
            double vy = fx.VelY + _rng.Range(-fx.VelSpreadY, fx.VelSpreadY);
            double life = _rng.Range(fx.Life);
            double phase = _rng.Range(0, Math.PI * 2);
            for (int c = 0; c < copies; c++)
            {
                if (_ps.Count >= MaxParticles) _ps.RemoveAt(0);
                int dir = fx.Mirror ? (c == 0 ? 1 : -1) : (fx.FollowFacing ? facing : 1);
                var p = new Particle
                {
                    Def = fx,
                    X = anchor.X + ox * dir,
                    Y = anchor.Y - oy, // JSON 的 y 正值 = 往上
                    Vx = vx * dir,
                    Vy = -vy,
                    Life = Math.Max(0.05, life),
                    Phase = phase,
                    Flip = dir < 0,
                };
                if (fx.World) { p.X += worldArt.X; p.Y += worldArt.Y; }
                _ps.Add(p);
            }
        }
    }

    public void Update(double dt)
    {
        for (int i = _ps.Count - 1; i >= 0; i--)
        {
            var p = _ps[i];
            p.Age += dt;
            if (p.Age >= p.Life) { _ps.RemoveAt(i); continue; }
            p.Vy += p.Def.Gravity * dt;
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
        }
    }

    public void Render(PixelCanvas canvas, Palette palette, bool back, Vec2 worldArt)
    {
        foreach (var p in _ps)
        {
            var d = p.Def;
            if (d.Back != back) continue;
            double u = p.Age / p.Life;
            if (d.BlinkOut && u > 0.72 && ((int)(p.Age * 20) & 1) == 1) continue;
            int frame = d.FrameTime > 0
                ? (int)(p.Age / d.FrameTime) % d.Frames.Length
                : Math.Min(d.Frames.Length - 1, (int)(u * d.Frames.Length));
            double x = p.X + (d.SwayAmp != 0 ? d.SwayAmp * Math.Sin(p.Age * d.SwayFreq * 2 * Math.PI + p.Phase) : 0);
            double y = p.Y;
            if (d.World) { x -= worldArt.X; y -= worldArt.Y; }
            d.Frames[frame].Draw(canvas, palette, (int)Math.Round(x), (int)Math.Round(y), p.Flip);
        }
    }
}

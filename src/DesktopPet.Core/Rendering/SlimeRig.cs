using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Rendering;

/// <summary>阻尼彈簧（用於果凍晃動、慣性擺動、配件甩動）。</summary>
public struct Spring
{
    public double X;
    public double V;

    public void Step(double dt, double freq, double damping)
    {
        double w = 2 * Math.PI * freq;
        double k = w * w, c = 2 * damping * w;
        int n = Math.Max(1, (int)Math.Ceiling(dt / (1.0 / 240)));
        double h = dt / n;
        for (int i = 0; i < n; i++)
        {
            V += (-k * X - c * V) * h;
            X += V * h;
        }
        if (Math.Abs(X) < 1e-5 && Math.Abs(V) < 1e-4) { X = 0; V = 0; }
    }
}

/// <summary>某一瞬間的姿勢（由動畫通道 + 系統狀態組合而成）。</summary>
public sealed class Pose
{
    public double SquashX = 1, SquashY = 1;
    public double Lean, Hop, ShiftX;
    public double Wobble, WobbleSpeed = 1.5;
    public double Alpha = 1, Dissolve = 1;
    public double LookX, LookY, FaceY;
    public string Eyes = "open";
    public string Mouth = "smile";
    public bool Blush;
    public readonly Dictionary<string, string> AccVariants = new(StringComparer.Ordinal);
    /// <summary>腳底到下方地面的距離（美術像素，用於影子）。</summary>
    public double GroundGap;
    public bool ShowShadow = true;
}

/// <summary>身體在畫布上的幾何（套用擠壓、傾斜之後）。</summary>
public readonly struct BodyGeom
{
    public readonly double Cx, FeetY, W, H, CyH, Rt, Rb, A, Lean, TopP, BotP, Peak;

    public BodyGeom(double cx, double feetY, double w, double h, double center, double sag, double lean, double topP, double botP, double peak)
    {
        Cx = cx;
        FeetY = feetY;
        W = Math.Max(2, w);
        H = Math.Max(2, h);
        CyH = H * center;
        Rt = Math.Max(0.5, H - CyH);
        Rb = Math.Max(0.5, CyH * (1 + sag));
        A = W / 2;
        Lean = lean;
        TopP = topP;
        BotP = botP;
        Peak = peak;
    }

    public double LeanAt(double hn) => Lean * Math.Pow(Math.Clamp(hn, 0, 1.2), 1.5);
    public double TopY => FeetY - H;
}

/// <summary>
/// 史萊姆的「程序化像素骨架」：身體形狀由參數即時算出（可以自由擠壓伸展），
/// 眼睛、嘴巴、配件、特效則是手繪像素 Stamp，貼在身體上保持銳利。
/// </summary>
public sealed class SlimeRig
{
    private static readonly (double X, double Y, double Z) Light = Normalize(-0.55, 0.65, 0.55);
    private static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

    public PetDefinition Def { get; }
    public Palette Palette { get; }
    public Spring Jiggle;
    public Spring Sway;
    public double FaceDir = 1;
    public double Time;

    private readonly Rng _rng;
    private double _nextBlink;
    private double _blinkT = -1;
    private bool _doubleBlink;
    private readonly AccState[] _acc;
    private readonly InnerParticle[] _inner;

    // 重複使用的緩衝區
    private readonly bool[] _mask;
    private readonly bool[] _outline;
    private readonly sbyte[] _band;
    private readonly float[] _nx, _ny, _light;

    private struct AccState
    {
        public double Px, Py, Vx, Vy;
        public bool Init;
    }

    private struct InnerParticle
    {
        public double X, H, Speed, Phase;
        public int Frame;
    }

    public SlimeRig(PetDefinition def, int seed)
    {
        Def = def;
        Palette = def.Palette.Clone();
        _rng = new Rng(seed);
        _nextBlink = _rng.Range(def.Face.BlinkInterval);
        _acc = new AccState[def.Accessories.Count];
        int n = def.Canvas.Width * def.Canvas.Height;
        _mask = new bool[n];
        _outline = new bool[n];
        _band = new sbyte[n];
        _nx = new float[n];
        _ny = new float[n];
        _light = new float[n];
        _inner = new InnerParticle[def.Inner?.Count ?? 0];
        for (int i = 0; i < _inner.Length; i++) ResetInner(ref _inner[i], true);
    }

    public void AddJiggle(double impulse) => Jiggle.V += impulse * 12;
    public void AddSway(double impulse) => Sway.V += impulse * 12;

    /// <summary>目前是否正在自動眨眼（給外部讀取）。</summary>
    public string? BlinkEyes { get; private set; }

    public BodyGeom Geometry(Pose pose)
    {
        var b = Def.Body;
        double j = Math.Clamp(Jiggle.X, -0.45, 0.45);
        double sy = Math.Max(0.2, pose.SquashY * (1 - j));
        double sx = Math.Max(0.2, pose.SquashX * (1 + j * 0.85));
        double lean = pose.Lean + Math.Clamp(Sway.X, -6, 6);
        double cx = Def.Canvas.OriginX + pose.ShiftX;
        double feet = Def.Canvas.OriginY + 1 - pose.Hop;
        // 騰空時底部變圓（不再被地面壓平）；被壓扁時底部更攤開
        double air = Math.Clamp((pose.Hop + Math.Min(pose.GroundGap, 10)) / 3.0, 0, 1);
        double sag = MathX.Lerp(b.Sag, -0.04, air) + Math.Max(0, 1 - sy) * 0.5;
        double botP = MathX.Lerp(b.BottomPower, 2.3, air);
        return new BodyGeom(cx, feet, b.Width * sx, b.Height * sy, b.Center, sag, lean, b.TopPower, botP, b.Peak);
    }

    /// <summary>推進內部狀態（彈簧、眨眼、配件慣性、調色盤循環…）。worldArt = 寵物在世界中的位置（美術像素）。</summary>
    public void Update(double dt, Pose pose, Vec2 worldArt, int facing)
    {
        if (dt <= 0) return;
        dt = Math.Min(dt, 0.1);
        Time += dt;
        var b = Def.Body;
        Jiggle.Step(dt, b.JiggleFreq, b.JiggleDamping);
        Sway.Step(dt, b.SwayFreq, b.SwayDamping);
        FaceDir = MathX.Approach(FaceDir, facing, dt * 9);

        // 調色盤循環
        foreach (var cyc in Def.PaletteCycles)
        {
            double p = MathX.Frac(Time / cyc.Period) * cyc.Colors.Length;
            int i0 = (int)p % cyc.Colors.Length;
            Palette[cyc.Key] = cyc.Smooth
                ? Argb.Lerp(cyc.Colors[i0], cyc.Colors[(i0 + 1) % cyc.Colors.Length], p - Math.Floor(p))
                : cyc.Colors[i0];
        }

        // 自動眨眼
        var face = Def.Face;
        BlinkEyes = null;
        if (face.AutoBlink && face.Eyes.ContainsKey("closed"))
        {
            const double len = 0.16;
            if (_blinkT >= 0)
            {
                _blinkT += dt;
                if (_blinkT < len)
                {
                    double u = _blinkT / len;
                    BlinkEyes = (u < 0.25 || u > 0.75) && face.Eyes.ContainsKey("half") ? "half" : "closed";
                }
                else
                {
                    _blinkT = -1;
                    if (_doubleBlink)
                    {
                        _doubleBlink = false;
                        _nextBlink = 0.1; // 連眨兩下
                    }
                }
            }
            else
            {
                _nextBlink -= dt;
                if (_nextBlink <= 0)
                {
                    _blinkT = 0;
                    if (_nextBlink > -1 && !_doubleBlink) _doubleBlink = _rng.Chance(face.DoubleBlinkChance);
                    _nextBlink = _rng.Range(face.BlinkInterval);
                }
            }
        }

        // 配件慣性（在世界座標中模擬，才會感受到移動與跳躍）
        var g = Geometry(pose);
        for (int i = 0; i < _acc.Length; i++)
        {
            var a = Def.Accessories[i];
            if (a.OrbitSpeed != 0) continue;
            var (ax, ay) = AnchorPoint(a.Anchor, g, pose);
            double wx = ax + worldArt.X, wy = ay + worldArt.Y;
            ref var s = ref _acc[i];
            if (!s.Init) { s.Px = wx; s.Py = wy; s.Init = true; }
            int n = Math.Max(1, (int)Math.Ceiling(dt * 240));
            double h = dt / n;
            for (int k = 0; k < n; k++)
            {
                s.Vx += (-a.Stiffness * (s.Px - wx) - a.Damping * s.Vx) * h;
                s.Vy += (-a.Stiffness * (s.Py - wy) - a.Damping * s.Vy) * h;
                s.Px += s.Vx * h;
                s.Py += s.Vy * h;
            }
            // 防止瞬移（拖曳、傳送）後甩太遠
            if (Math.Abs(s.Px - wx) > 20 || Math.Abs(s.Py - wy) > 20) { s.Px = wx; s.Py = wy; s.Vx = s.Vy = 0; }
        }

        // 身體內部粒子
        if (Def.Inner is { } inner)
            for (int i = 0; i < _inner.Length; i++)
            {
                ref var p = ref _inner[i];
                if (inner.Motion == "rise")
                {
                    p.H += p.Speed * dt / Math.Max(4, Def.Body.Height);
                    if (p.H > 0.92) ResetInner(ref p, false);
                }
                p.Phase += dt;
                if (p.Phase >= inner.FrameTime)
                {
                    p.Phase -= inner.FrameTime;
                    p.Frame++;
                    if (inner.Motion == "twinkle" && p.Frame >= inner.Stamps.Length * 3 && _rng.Chance(0.3)) ResetInner(ref p, false);
                }
            }
    }

    private void ResetInner(ref InnerParticle p, bool initial)
    {
        var inner = Def.Inner;
        if (inner == null) return;
        p.X = _rng.Range(-0.65, 0.65);
        p.H = inner.Motion == "rise" ? (initial ? _rng.Range(0.1, 0.8) : _rng.Range(0.05, 0.2)) : _rng.Range(0.18, 0.8);
        p.Speed = inner.Speed * _rng.Range(0.7, 1.3);
        p.Phase = _rng.Range(0, inner.FrameTime);
        p.Frame = _rng.Int(0, Math.Max(1, inner.Stamps.Length * 2));
    }

    public (double X, double Y) AnchorPoint(string anchor, BodyGeom g, Pose pose)
    {
        var face = Def.Face;
        switch (anchor)
        {
            case "face":
            {
                double fh = Math.Clamp(face.Y + pose.FaceY, 0, 1);
                return (g.Cx + g.LeanAt(fh) + FaceDir * face.Shift, g.FeetY - fh * g.H);
            }
            case "center": return (g.Cx + g.LeanAt(0.5), g.FeetY - g.H * 0.5);
            case "bottom":
            case "feet": return (g.Cx, g.FeetY);
            default: return (g.Cx + g.LeanAt(1), g.TopY);
        }
    }

    private bool Inside(in BodyGeom g, double u, double v, double skirtMin, out double nx, out double ny)
    {
        nx = 0;
        ny = 0;
        if (v < skirtMin) return false;
        double dx = Math.Abs(u) / g.A;
        if (dx > 1) return false;
        double dy, p;
        if (v >= g.CyH)
        {
            double rt = g.Rt;
            if (g.Peak > 0) rt *= 1 + g.Peak * Math.Pow(Math.Max(0, 1 - dx), 2);
            dy = (v - g.CyH) / rt;
            p = g.TopP;
            ny = dy;
        }
        else
        {
            dy = (g.CyH - v) / g.Rb;
            p = g.BotP;
            ny = -dy;
        }
        if (dy > 1) return false;
        if (Math.Pow(dx, p) + Math.Pow(dy, p) > 1) return false;
        nx = Math.Clamp(u / g.A, -1, 1);
        return true;
    }

    /// <summary>把目前姿勢畫到畫布上（畫布需先清空）。</summary>
    public void Render(PixelCanvas canvas, Pose pose, EffectSystem? fx, Vec2 worldArt)
    {
        var def = Def;
        var b = def.Body;
        var pal = Palette;
        var g = Geometry(pose);
        int cw = canvas.Width, ch = canvas.Height;

        // 1. 影子
        if (b.Shadow && pose.ShowShadow)
        {
            double gap = pose.Hop + pose.GroundGap;
            if (gap < 30)
            {
                double shrink = 1 - Math.Clamp(gap / 40, 0, 0.6);
                int sy = def.Canvas.OriginY + (int)Math.Round(pose.GroundGap);
                double half = b.Width * 0.5 * shrink * Math.Clamp(pose.SquashX, 0.8, 1.4);
                double cx = def.Canvas.OriginX + pose.ShiftX;
                uint col = Argb.WithAlpha(b.ShadowColor, 1 - Math.Clamp(gap / 40, 0, 0.6));
                for (int row = 0; row < 2; row++)
                {
                    double hw = row == 0 ? half * 0.98 : half * 0.72;
                    int x0 = (int)Math.Round(cx - hw), x1 = (int)Math.Round(cx + hw);
                    for (int x = x0; x < x1; x++) canvas.Blend(x, sy + row, col);
                }
            }
        }

        // 2. 後層配件與特效
        DrawAccessories(canvas, pose, g, worldArt, back: true);
        fx?.Render(canvas, pal, back: true, worldArt);

        // 3. 身體遮罩與光影
        Array.Clear(_mask);
        Array.Clear(_outline);
        int yTop = Math.Max(0, (int)Math.Floor(g.TopY - Math.Abs(pose.Wobble) - g.Rt * g.Peak - 1));
        int yBot = Math.Min(ch - 1, (int)Math.Ceiling(g.FeetY + 1));
        double reach = g.A + Math.Abs(g.Lean) + Math.Abs(pose.Wobble) + 2;
        int xL = Math.Max(0, (int)Math.Floor(g.Cx - reach)), xR = Math.Min(cw - 1, (int)Math.Ceiling(g.Cx + reach));
        double wobPhase = Time * pose.WobbleSpeed * 2 * Math.PI;
        double skirtPhase = Time * b.SkirtSpeed * 2 * Math.PI;
        var (lx, ly, lz) = Light;
        var th = b.Thresholds;
        bool any = false;

        for (int py = yTop; py <= yBot; py++)
        {
            double v = g.FeetY - (py + 0.5);
            double hn = v / g.H;
            double shift = g.LeanAt(hn) + pose.Wobble * Math.Sin(wobPhase - hn * 2.4) * Math.Clamp(hn, 0, 1);
            for (int px = xL; px <= xR; px++)
            {
                double u = px + 0.5 - g.Cx - shift;
                double skirtMin = b.SkirtAmplitude > 0
                    ? b.SkirtAmplitude * (0.5 + 0.5 * Math.Sin(u / g.A * Math.PI * b.SkirtWaves + skirtPhase))
                    : 0;
                if (!Inside(g, u, v, skirtMin, out double nx, out double ny)) continue;
                int i = py * cw + px;
                _mask[i] = true;
                any = true;
                double nz = Math.Sqrt(Math.Max(0, 1 - nx * nx - ny * ny));
                double l = nx * lx + ny * ly + nz * lz;
                _nx[i] = (float)nx;
                _ny[i] = (float)ny;
                _light[i] = (float)l;
                sbyte band = (sbyte)(l < th[0] ? 0 : l < th[1] ? 1 : l < th[2] ? 2 : 3);
                if (v < skirtMin + 1.0 && band > 0) band--;
                _band[i] = band;
            }
        }

        if (any)
        {
            // 輪廓（身體內側一圈，四鄰有空白者）
            for (int py = yTop; py <= yBot; py++)
                for (int px = xL; px <= xR; px++)
                {
                    int i = py * cw + px;
                    if (!_mask[i]) continue;
                    if (px == 0 || py == 0 || px == cw - 1 || py == ch - 1
                        || !_mask[i - 1] || !_mask[i + 1] || !_mask[i - cw] || !_mask[i + cw])
                        _outline[i] = true;
                }

            // 去除孤立雜點（色階邊界更乾淨）
            for (int py = yTop + 1; py < yBot; py++)
                for (int px = xL + 1; px < xR; px++)
                {
                    int i = py * cw + px;
                    if (!_mask[i] || _outline[i]) continue;
                    sbyte me = _band[i];
                    int same = 0, other = -1, otherCount = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int j = k switch { 0 => i - 1, 1 => i + 1, 2 => i - cw, _ => i + cw };
                        if (!_mask[j] || _outline[j]) continue;
                        if (_band[j] == me) same++;
                        else { other = _band[j]; otherCount++; }
                    }
                    if (same == 0 && otherCount >= 3) _band[i] = (sbyte)other;
                }

            // 反光：右下內緣稍微提亮，做出果凍的通透感
            if (b.RimLight)
                for (int py = yTop + 1; py < yBot; py++)
                    for (int px = xL + 1; px < xR; px++)
                    {
                        int i = py * cw + px;
                        if (!_mask[i] || _outline[i]) continue;
                        if (!(_outline[i - 1] || _outline[i + 1] || _outline[i - cw] || _outline[i + cw])) continue;
                        if (_nx[i] > 0.35 && _ny[i] < 0.05 && _band[i] == 0) _band[i] = 1;
                    }

            double bodyAlpha = b.Alpha;
            for (int py = yTop; py <= yBot; py++)
                for (int px = xL; px <= xR; px++)
                {
                    int i = py * cw + px;
                    if (!_mask[i]) continue;
                    uint c;
                    if (_outline[i])
                    {
                        bool lit = _light[i] > th[1] + 0.05 && _ny[i] > -0.2;
                        c = pal[lit ? b.OutlineLit : b.Outline];
                    }
                    else c = pal[b.Ramp[_band[i]]];
                    if (bodyAlpha < 1) c = Argb.WithAlpha(c, bodyAlpha);
                    canvas.Blend(px, py, c);
                }

            bool IsFill(int x, int y) => (uint)x < (uint)cw && (uint)y < (uint)ch && _mask[y * cw + x] && !_outline[y * cw + x];
            bool IsBody(int x, int y) => (uint)x < (uint)cw && (uint)y < (uint)ch && _mask[y * cw + x];

            // 4. 身體花紋、內部粒子、高光
            foreach (var pat in def.Patterns)
            {
                int x = (int)Math.Round(g.Cx + g.LeanAt(pat.Y) + pat.X * g.A);
                int y = (int)Math.Round(g.FeetY - pat.Y * g.H);
                pat.Stamp.Draw(canvas, pal, x, y, false, bodyAlpha, IsFill);
            }
            if (def.Inner is { } inner)
                foreach (var p in _inner)
                {
                    var st = inner.Motion == "twinkle"
                        ? inner.Stamps[Math.Min(inner.Stamps.Length - 1, PingPong(p.Frame, inner.Stamps.Length))]
                        : inner.Stamps[p.Frame % inner.Stamps.Length];
                    int x = (int)Math.Round(g.Cx + g.LeanAt(p.H) + p.X * g.A * 0.8);
                    int y = (int)Math.Round(g.FeetY - p.H * g.H);
                    st.Draw(canvas, pal, x, y, false, 1, IsFill);
                }
            if (b.HighlightStamp != null && def.Stamps.TryGetValue(b.HighlightStamp, out var hl))
            {
                int x = (int)Math.Round(g.Cx + g.LeanAt(b.HighlightY) + b.HighlightX * g.A);
                int y = (int)Math.Round(g.FeetY - b.HighlightY * g.H);
                hl.Draw(canvas, pal, x, y, false, 1, IsFill);
            }

            // 5. 臉
            DrawFace(canvas, pose, g, IsFill, IsBody);
        }

        // 6. 前層配件與特效
        DrawAccessories(canvas, pose, g, worldArt, back: false);
        fx?.Render(canvas, pal, back: false, worldArt);

        // 7. 整體淡出／溶解
        if (pose.Dissolve < 1 || pose.Alpha < 1)
        {
            double dis = Math.Clamp(pose.Dissolve, 0, 1);
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    int i = y * cw + x;
                    uint c = canvas.Pixels[i];
                    if (Argb.A(c) == 0) continue;
                    if (dis < 1 && (Bayer4[(y & 3) * 4 + (x & 3)] + 0.5) / 16.0 >= dis) { canvas.Pixels[i] = 0; continue; }
                    if (pose.Alpha < 1) canvas.Pixels[i] = Argb.WithAlpha(c, Math.Clamp(pose.Alpha, 0, 1));
                }
        }
    }

    private static int PingPong(int frame, int n)
    {
        if (n <= 1) return 0;
        int period = (n - 1) * 2;
        int f = frame % period;
        return f < n ? f : period - f;
    }

    private void DrawFace(PixelCanvas canvas, Pose pose, BodyGeom g, Func<int, int, bool> isFill, Func<int, int, bool> isBody)
    {
        var face = Def.Face;
        var pal = Palette;
        double fh = Math.Clamp(face.Y + pose.FaceY, 0, 1);
        double ecx = g.Cx + g.LeanAt(fh) + FaceDir * face.Shift + pose.LookX;
        int ey = (int)Math.Round(g.FeetY - fh * g.H + pose.LookY);
        double sx = g.W / Def.Body.Width;
        double sy = g.H / Def.Body.Height;
        int spacing = Math.Max(2, (int)Math.Round(face.EyeSpacing * (0.65 + 0.35 * sx)));
        int lx = (int)Math.Round(ecx - spacing / 2.0);
        int rx = lx + spacing;

        string eyes = pose.Eyes;
        if (BlinkEyes != null && eyes == face.DefaultEyes) eyes = BlinkEyes;
        if (!face.Eyes.TryGetValue(eyes, out var eyePair) && !face.Eyes.TryGetValue(face.DefaultEyes, out eyePair)) return;

        if (pose.Blush && face.Blush != null)
        {
            face.Blush.Draw(canvas, pal, lx - face.BlushDx, ey + face.BlushDy, false, 1, isFill);
            face.Blush.Draw(canvas, pal, rx + face.BlushDx, ey + face.BlushDy, true, 1, isFill);
        }
        eyePair.Left.Draw(canvas, pal, lx, ey, false, 1, isBody);
        eyePair.Right.Draw(canvas, pal, rx, ey, false, 1, isBody);

        if (pose.Mouth != "none" && (face.Mouths.TryGetValue(pose.Mouth, out var mouth) || face.Mouths.TryGetValue(face.DefaultMouth, out mouth)))
        {
            int my = ey + (int)Math.Round(face.MouthY * (0.55 + 0.45 * sy));
            int mx = (int)Math.Round((lx + rx) / 2.0 + pose.LookX * 0.3);
            mouth.Draw(canvas, pal, mx, my, false, 1, isBody);
        }
    }

    private void DrawAccessories(PixelCanvas canvas, Pose pose, BodyGeom g, Vec2 worldArt, bool back)
    {
        for (int i = 0; i < Def.Accessories.Count; i++)
        {
            var a = Def.Accessories[i];
            pose.AccVariants.TryGetValue(a.Id, out var forced);
            if (forced == "hidden") continue;
            var (ax, ay) = AnchorPoint(a.Anchor, g, pose);
            bool flip = a.FlipWithFacing && FaceDir < 0;
            double ox = flip ? -a.X : a.X;
            bool isBack;
            double x, y;
            string variant = "center";
            if (a.OrbitSpeed != 0)
            {
                double ang = Time * a.OrbitSpeed * 2 * Math.PI;
                x = ax + ox + Math.Cos(ang) * a.OrbitRadiusX;
                y = ay + a.Y + Math.Sin(ang) * a.OrbitRadiusY;
                isBack = Math.Sin(ang) < 0;
            }
            else
            {
                var s = _acc[i];
                double dx = 0, dy = 0;
                if (s.Init)
                {
                    dx = Math.Clamp(s.Px - (ax + worldArt.X), -a.MaxOffset, a.MaxOffset);
                    dy = Math.Clamp(s.Py - (ay + worldArt.Y), -a.MaxOffset, a.MaxOffset);
                }
                x = ax + ox + dx * 0.6;
                y = ay + a.Y + dy * 0.5;
                isBack = a.Layer == "back";
                if (dx < -a.TiltThreshold && a.Stamps.ContainsKey("left")) variant = "left";
                else if (dx > a.TiltThreshold && a.Stamps.ContainsKey("right")) variant = "right";
            }
            if (isBack != back) continue;
            if (forced != null && forced != "auto" && a.Stamps.ContainsKey(forced)) variant = forced;
            if (!a.Stamps.TryGetValue(variant, out var st)) st = a.Stamps["center"];
            st.Draw(canvas, Palette, (int)Math.Round(x), (int)Math.Round(y), flip, a.Alpha);
        }
    }

    private static (double, double, double) Normalize(double x, double y, double z)
    {
        double l = Math.Sqrt(x * x + y * y + z * z);
        return (x / l, y / l, z / l);
    }
}

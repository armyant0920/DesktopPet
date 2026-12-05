using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Features.Jobs;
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
        /// <summary>模擬使用者在畫面下方的輸入框打字（寵物要讓路）。</summary>
        public bool Typing;
        /// <summary>所有寵物的活動範圍（螢幕 x）；null = 不限。</summary>
        public Range2? Area;
        /// <summary>模擬使用者把寵物丟向別的寵物（輪流：從旁邊丟過去、從上面掉在頭上）。</summary>
        public bool Throw;
        /// <summary>手上工作的狀態變化（秒數 → 狀態；Seen = 使用者看過了）。每隻寵物錯開 1.5 秒。</summary>
        public List<(double Time, JobState? State, bool Seen)>? Job;
        /// <summary>工作在視窗裡（第 i 隻寵物的工作在第 i 個視窗）：工作中的寵物站到那個視窗上。</summary>
        public bool JobWindow;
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
        foreach (var p in pets) p.Area = o.Area;
        world.SetPets(pets);
        var typing = o.Typing ? new FakeTyping(world, o.Seed) : null;
        var thrower = o.Throw && pets.Count >= 2 ? new FakeThrower(o.Seed) : null;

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
        if (o.Job != null && !o.Cursor)
        {
            // 滑鼠停在右下方（需要你的時候寵物會往這邊靠）
            world.CursorKnown = true;
            world.Cursor = new Vec2(o.Width * 0.85, o.Height - TestDesktop.Taskbar - 60);
        }

        for (int step = 0; step < total; step++)
        {
            double t = step * simDt;
            if (o.Cursor) DriveCursor(world, pets, t, ref clicked);
            mover?.Update(simDt);
            typing?.Update(t, simDt);
            thrower?.Update(world, pets, t);
            if (o.Job != null)
                for (int i = 0; i < pets.Count; i++)
                {
                    var cue = o.Job.LastOrDefault(j => j.Time + i * 1.5 <= t);
                    if (cue == default || cue.State == pets[i].Work && cue.Seen == pets[i].WorkSeen) continue;
                    if (o.JobWindow && world.Windows.Count > 0)
                        pets[i].SetWorkWindow(Job.IsAtWork(cue.State, cue.Seen) ? world.Windows[i % world.Windows.Count].Handle : 0);
                    pets[i].SetWork(cue.State, cue.Seen);
                }
            foreach (var p in pets) p.Update(simDt);

            for (int i = 0; i < pets.Count; i++)
            {
                var p = pets[i];
                string state = $"{p.Brain.CurrentName ?? "-"}/{p.Anim.Current?.Name}";
                if (state != last[i])
                {
                    if (o.Trace) log.Add($"{t,6:0.00}s {p.Def.Id,-7} {state,-28} pos={p.Pos} {(p.Grounded ? p.Ground?.Kind.ToString() : p.Clinging ? "Wall" : p.Scripted ? "Script" : "air")}{(p.IsResident ? (p.AtHome() ? " 在家" : " 不在家") : p.WorkPlace != null ? (p.AtStation() ? " 在工作視窗上" : " 不在工作視窗上") : "")}{(p.InTheWay ? " 擋到打字" : "")}{(p.Work is { } js ? $" 工作={js}{(p.WorkSeen ? "（看過）" : "")}" : "")}");
                    last[i] = state;
                }
            }

            if (step % stepsPerFrame == 0 || step % snapEvery == 0)
            {
                var scene = DrawScene(world, pets, canvas, o, typing);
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

    private static PixelCanvas DrawScene(World world, List<Pet> pets, PixelCanvas petCanvas, Options o, FakeTyping? typing)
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
        if (o.Area is { } area)
        {
            // 活動範圍：工作列上的綠色帶子
            int l = (int)Math.Max(0, area.Min), r = (int)Math.Min(o.Width, area.Max), top = o.Height - TestDesktop.Taskbar;
            c.FillRect(l, top, r - l, 5, 0xC060D080);
            c.FillRect(l, top - 10, 2, 15, 0xFF60D080, blend: false);
            c.FillRect(r - 2, top - 10, 2, 15, 0xFF60D080, blend: false);
            MiniFont.Draw(c, "AREA", l + 4, top + 8, 0xFF60D080);
        }
        typing?.Draw(c);
        foreach (var p in pets)
        {
            p.Render(petCanvas);
            var (ox, oy) = p.CanvasOrigin;
            c.Draw(petCanvas, ox, oy, (int)p.Scale, p.Fade);
            if (p.Work is { } js)
            {
                var label = js switch
                {
                    JobState.Working => "WORK",
                    JobState.NeedsYou => p.WorkSeen ? "WAIT" : "CALL",
                    JobState.Done => "DONE",
                    JobState.Failed => "FAIL",
                    _ => "",
                };
                MiniFont.Draw(c, label, (int)(p.Pos.X - label.Length * 2), (int)(p.Pos.Y + 4), 0xFFFFFFFF);
            }
        }
        if (world.KeepClear is { } zone)
        {
            // 要讓開的範圍：橘色虛線
            int zl = (int)zone.Left, zt = (int)zone.Top, zr = (int)zone.Right - 1, zb = (int)zone.Bottom - 1;
            for (int x = zl; x <= zr; x++) if ((x / 4) % 2 == 0) { c.Set(x, zt, 0xFFFF9A3C); c.Set(x, zb, 0xFFFF9A3C); }
            for (int y = zt; y <= zb; y++) if ((y / 4) % 2 == 0) { c.Set(zl, y, 0xFFFF9A3C); c.Set(zr, y, 0xFFFF9A3C); }
            MiniFont.Draw(c, "TYPING", zl + 3, zt + 3, 0xFFFF9A3C);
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

    /// <summary>
    /// 假的打字：畫面下方有兩個輸入框（像聊天程式的輸入列、搜尋框），分兩段時間打字，中間停下來。
    /// 和 App 一樣只把「插入點在哪」交給 <see cref="TypingTracker"/>。
    /// </summary>
    private sealed class FakeTyping
    {
        private readonly World _world;
        private readonly Rng _rng;
        private readonly RectD[] _boxes;
        private readonly (double From, double To, int Box)[] _bursts = { (2.5, 8.5, 0), (15, 20, 1) };
        private readonly TypingTracker _tracker = new();
        private readonly int[] _chars;
        private double _next;
        private double _t;

        public FakeTyping(World world, int seed)
        {
            _world = world;
            _rng = new Rng(seed * 7 + 1);
            var b = world.Bounds;
            double floor = world.NearestFloor(b.CenterX).Top;
            _boxes = new[]
            {
                new RectD(Math.Round(b.Width * 0.34), floor - 36, Math.Round(b.Width * 0.74), floor - 10),
                new RectD(Math.Round(b.Width * 0.04), floor - 36, Math.Round(b.Width * 0.30), floor - 10),
            };
            _chars = new int[_boxes.Length];
        }

        private static RectD Caret(RectD box, int chars) => RectD.FromXYWH(box.Left + 8 + chars * 6, box.Top + 6, 1, box.Height - 12);

        public void Update(double t, double dt)
        {
            _t = t;
            foreach (var (from, to, i) in _bursts)
            {
                if (t < from || t >= to || t < _next) continue;
                var box = _boxes[i];
                // 打滿一行 = 送出，清空
                if (box.Left + 8 + (_chars[i] + 1) * 6 > box.Right - 8) _chars[i] = 0;
                _chars[i]++;
                if (TypingZone.From(Caret(box, _chars[i]), box, null, _world.Bounds) is var (zone, source))
                    _tracker.Typed(zone, source);
                _next = t + _rng.Range(0.06, 0.2) + (_rng.Chance(0.08) ? 0.6 : 0);
            }
            _tracker.Update(dt);
            _world.KeepClear = _tracker.Zone;
        }

        public void Draw(PixelCanvas c)
        {
            for (int i = 0; i < _boxes.Length; i++)
            {
                var box = _boxes[i];
                c.FillRect((int)box.Left, (int)box.Top, (int)box.Width, (int)box.Height, 0xFFFDFDFD, blend: false);
                c.StrokeRect((int)box.Left, (int)box.Top, (int)box.Width, (int)box.Height, 0xFF8C96A8);
                for (int k = 0; k < _chars[i]; k++)
                    if (k % 7 != 6) c.FillRect((int)box.Left + 8 + k * 6, (int)box.Top + 9, 5, 8, 0xFF3A4150, blend: false);
                bool typingHere = _bursts.Any(x => x.Box == i && _t >= x.From && _t < x.To + 1);
                if (typingHere && (int)(_t * 2.5) % 2 == 0)
                {
                    var caret = Caret(box, _chars[i]);
                    c.FillRect((int)caret.Left + 1, (int)caret.Top, 1, (int)caret.Height, 0xFF1A1E26, blend: false);
                }
            }
        }
    }

    /// <summary>
    /// 假的「把寵物丟過去」：每隔幾秒拿起一隻，輪流從旁邊丟向另一隻（撞飛）、或拿到牠頭上放手（彈開）。
    /// </summary>
    private sealed class FakeThrower
    {
        private readonly Rng _rng;
        private Pet? _held, _target;
        private double _until, _next = 2.5;
        private int _side = 1;
        private bool _drop = true;

        public FakeThrower(int seed) => _rng = new Rng(seed * 13 + 5);

        public void Update(World world, List<Pet> pets, double t)
        {
            if (_held is { } held && _target is { } target)
            {
                world.CursorKnown = true;
                world.MouseButtonDown = true;
                // 從旁邊丟：身體和對方差不多高；掉在頭上：拿到正上方
                var aim = _drop
                    ? new Vec2(target.Pos.X + 2, target.Pos.Y - 230)
                    : new Vec2(target.Pos.X - _side * 200, target.Pos.Y - 18 * held.Scale / 2 - held.BodyHeight * 1.05);
                world.Cursor = new Vec2(MathX.Lerp(world.Cursor.X, aim.X, 0.25), MathX.Lerp(world.Cursor.Y, aim.Y, 0.25));
                held.DragTo(world.Cursor);
                if (t < _until) return;
                world.MouseButtonDown = false;
                held.EndDrag(_drop ? Vec2.Zero : new Vec2(_side * 1300, -120));
                _held = null;
                _next = t + _rng.Range(3.5, 5.5);
                return;
            }
            if (t < _next) return;
            var targets = pets.Where(p => p.Standing && !p.Asleep).ToList();
            if (targets.Count == 0) return;
            var tg = targets[_rng.Int(0, targets.Count)];
            var movers = pets.Where(p => p != tg && !p.Dragged && (p.Grounded || p.Def.Movement.Mode == MoveMode.Float)).ToList();
            if (movers.Count == 0) return;
            var h = movers[_rng.Int(0, movers.Count)];
            _drop = !_drop;
            _side = tg.Pos.X - 200 < world.Bounds.Left + 40 ? 1 : tg.Pos.X + 200 > world.Bounds.Right - 40 ? -1 : _rng.Sign();
            var r = h.BodyRect;
            world.Cursor = new Vec2(r.CenterX, r.Top + 4);
            h.BeginDrag(world.Cursor);
            _held = h;
            _target = tg;
            _until = t + 0.9;
        }
    }

    /// <summary>快速壓力測試：隨機點擊、拖曳、丟擲，確認不會當掉或跑出畫面。</summary>
    public static void SmokeTest(PetDefinition def, double seconds) => TestDesktop.SmokeTest(def, seconds);
}

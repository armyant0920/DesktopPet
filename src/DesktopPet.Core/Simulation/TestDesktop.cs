using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>模擬用的假桌面（圖示、工作列）與「煙霧測試」：讓寵物亂跑一陣子，確認不會當掉或飛出畫面。</summary>
public static class TestDesktop
{
    public const int Taskbar = 36;

    /// <param name="windows">放幾個假的資料夾視窗（0～3）。</param>
    public static World MakeWorld(int w, int h, int icons, int seed, double scale, int windows = 0)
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
        var wins = MakeWindows(w, h, windows);
        // 被視窗蓋住的圖示不能站
        foreach (var icon in list)
            icon.Covered = wins.Any(x => x.Frame.Intersects(icon.ImageRect));
        world.SetIcons(list);
        world.SetWindows(wins);
        return world;
    }

    /// <summary>假的資料夾視窗（由前到後），已算好被擋住的邊。</summary>
    public static List<WindowSurface> MakeWindows(int w, int h, int count)
    {
        var specs = new (double L, double T, double W, double H, string Name)[]
        {
            (0.58, 0.16, 0.30, 0.38, "相片"),
            (0.30, 0.30, 0.34, 0.42, "文件"),
            (0.08, 0.55, 0.22, 0.30, "下載"),
        };
        var list = new List<WindowSurface>();
        for (int i = 0; i < Math.Min(count, specs.Length); i++)
        {
            var (l, t, ww, hh, name) = specs[i];
            list.Add(new WindowSurface(1000 + i, RectD.FromXYWH(Math.Round(w * l), Math.Round(h * t), Math.Round(w * ww), Math.Round(h * hh)))
            {
                Title = name,
                FolderPath = @"C:\Users\Pet\" + name,
            });
        }
        WindowGeometry.Expose(list);
        return list;
    }

    /// <summary>
    /// 模擬使用者動視窗：拖著移動、拉大小、最小化又還原（給煙霧測試與 petkit sim）。
    /// 每一格呼叫一次。
    /// </summary>
    public sealed class WindowMover
    {
        private readonly World _world;
        private readonly Rng _rng;
        private WindowSurface? _target;
        private RectD _from, _to;
        private double _t, _dur, _wait, _hiddenFor;

        public WindowMover(World world, int seed)
        {
            _world = world;
            _rng = new Rng(seed);
            _wait = 3;
        }

        public void Update(double dt)
        {
            if (_world.Windows.Count == 0) return;
            if (_hiddenFor > 0)
            {
                _hiddenFor -= dt;
                if (_hiddenFor <= 0 && _target != null) Apply(_target, _target.Frame, true);
                return;
            }
            if (_target == null)
            {
                _wait -= dt;
                if (_wait > 0) return;
                _target = _world.Windows[_rng.Int(0, _world.Windows.Count)];
                _from = _target.Frame;
                var b = _world.Bounds;
                double r = _rng.Next();
                if (r < 0.15)
                {
                    // 最小化一下再還原
                    Apply(_target, _from, false);
                    _hiddenFor = _rng.Range(1, 3);
                    _wait = _rng.Range(3, 8);
                    return;
                }
                double dx = _rng.Range(-220, 220), dy = _rng.Range(-120, 120);
                _to = r < 0.3
                    ? new RectD(_from.Left, _from.Top, _from.Right + dx * 0.5, _from.Bottom + dy * 0.5) // 拉右下角改大小
                    : new RectD(_from.Left + dx, _from.Top + dy, _from.Right + dx, _from.Bottom + dy);
                // 保持在螢幕內、有合理大小
                double wdt = Math.Clamp(_to.Width, 160, b.Width * 0.6), hgt = Math.Clamp(_to.Height, 120, b.Height * 0.6);
                double left = Math.Clamp(_to.Left, b.Left, b.Right - wdt), top = Math.Clamp(_to.Top, b.Top, b.Bottom - 40 - hgt);
                _to = RectD.FromXYWH(left, top, wdt, hgt);
                _t = 0;
                _dur = _rng.Range(0.4, 1.5);
                return;
            }
            _t += dt;
            double p = Math.Min(1, _t / _dur);
            var cur = new RectD(MathX.Lerp(_from.Left, _to.Left, p), MathX.Lerp(_from.Top, _to.Top, p),
                MathX.Lerp(_from.Right, _to.Right, p), MathX.Lerp(_from.Bottom, _to.Bottom, p));
            Apply(_target, new RectD(Math.Round(cur.Left), Math.Round(cur.Top), Math.Round(cur.Right), Math.Round(cur.Bottom)), true);
            if (p >= 1)
            {
                _target = null;
                _wait = _rng.Range(2, 7);
            }
        }

        private void Apply(WindowSurface w, RectD frame, bool visible)
        {
            _world.UpdateWindow(w.Handle, frame, visible);
            WindowGeometry.Expose(_world.Windows);
            _world.Rebuild();
        }
    }

    private static DesktopIcon MakeIcon(string name, double x, double y, double cw, double ch, double img)
        => new()
        {
            Name = name,
            ItemRect = RectD.FromXYWH(x, y, cw, ch),
            ImageRect = RectD.FromXYWH(x + (cw - img) / 2, y + img * 0.12, img, img),
        };

    /// <summary>
    /// 在假桌面上跑 <paramref name="seconds"/> 秒（含隨機點擊、拖曳、丟出去、強制睡覺）。
    /// 出問題時丟出 <see cref="InvalidOperationException"/>，訊息說明發生了什麼。
    /// </summary>
    public static void SmokeTest(PetDefinition def, double seconds, bool resident = false)
    {
        var world = MakeWorld(1280, 720, 12, 3, 2, windows: 3);
        var mover = new WindowMover(world, 9);
        var pet = new Pet(def, world, 2, 11);
        pet.PlaceOnFloor(640);
        if (resident) pet.HomeKey = world.Windows[1].FolderKey;
        // 同一種的同伴：測試保持距離、撞到、被丟過去撞飛
        var buddy = new Pet(def, world, 2, 23);
        buddy.PlaceOnFloor(700);
        world.SetPets(new[] { pet, buddy });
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
            // 使用者打字（要讓路）、設定活動範圍
            if (rng.Chance(0.003))
                world.KeepClear = world.KeepClear == null
                    ? RectD.FromXYWH(rng.Range(0, 1000), rng.Range(100, 650), rng.Range(80, 500), rng.Range(30, 160)) : null;
            if (rng.Chance(0.002))
            {
                double a = rng.Range(0, 1200);
                pet.Area = pet.Area == null ? new Range2(a, a + rng.Range(10, 600)) : null;
            }
            // 同伴接到在某個視窗裡的工作（站到那個視窗上）、做完了（跳下來）
            if (rng.Chance(0.002))
            {
                bool start = buddy.WorkWindow == 0;
                buddy.SetWorkWindow(start ? world.Windows[rng.Int(0, world.Windows.Count)].Handle : 0);
                buddy.SetWork(start ? JobState.Working : null, true);
            }
            if (rng.Chance(0.002) && buddy.Grounded)
            {
                // 把寵物往同伴身上丟
                pet.BeginDrag(new Vec2(buddy.Pos.X - 200, buddy.Pos.Y - 120));
                pet.Update(dt);
                pet.EndDrag(new Vec2(1200, 300));
            }
            mover.Update(dt);
            pet.Update(dt);
            buddy.Update(dt);
            foreach (var p in new[] { pet, buddy })
            {
                if (!MathX.IsFinite(p.Pos.X) || !MathX.IsFinite(p.Pos.Y))
                    throw new InvalidOperationException($"位置變成 NaN（t={t:0.0}s）");
                var b = world.Bounds;
                if (p.Pos.X < b.Left - 1 || p.Pos.X > b.Right + 1 || p.Pos.Y > b.Bottom + 1)
                    throw new InvalidOperationException($"跑出畫面 {p.Pos}（t={t:0.0}s，{p}）");
            }
        }
    }
}

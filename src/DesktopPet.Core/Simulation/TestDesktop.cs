using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>模擬用的假桌面（圖示、工作列）與「煙霧測試」：讓寵物亂跑一陣子，確認不會當掉或飛出畫面。</summary>
public static class TestDesktop
{
    public const int Taskbar = 36;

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

    /// <summary>
    /// 在假桌面上跑 <paramref name="seconds"/> 秒（含隨機點擊、拖曳、丟出去、強制睡覺）。
    /// 出問題時丟出 <see cref="InvalidOperationException"/>，訊息說明發生了什麼。
    /// </summary>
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

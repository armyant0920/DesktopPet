using DesktopPet.Core.Definitions;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Tests;

/// <summary>和資料夾視窗互動：平台與牆、跟著視窗移動、爬上去、掉下來、住在資料夾裡的寵物回家。</summary>
public class WindowTests
{
    public static IEnumerable<object[]> PetIds() => TestUtil.Library.Playable.Select(p => new object[] { p.Id });
    public static IEnumerable<object[]> WalkingPetIds() => TestUtil.Library.Playable
        .Where(p => p.Movement.Mode != MoveMode.Float).Select(p => new object[] { p.Id });

    private const double Dt = 1 / 30.0;

    /// <summary>1280×720 的螢幕，一個視窗在 (500,300)–(900,620)。</summary>
    private static (World World, WindowSurface Window) OneWindow(RectD? frame = null)
    {
        var world = World.SingleScreen(1280, 720, 40);
        var win = new WindowSurface(1, frame ?? new RectD(500, 300, 900, 620)) { Title = "文件", FolderPath = @"C:\Docs\" };
        world.SetWindows(new[] { win });
        return (world, world.Windows[0]);
    }

    private static Pet MakePet(string id, World world, int seed = 7)
    {
        var pet = new Pet(TestUtil.Library.Get(id)!, world, 2, seed);
        return pet;
    }

    private static void Run(Pet pet, double seconds, Func<bool>? until = null)
    {
        for (double t = 0; t < seconds; t += Dt)
        {
            pet.Update(Dt);
            Assert.True(MathX.IsFinite(pet.Pos.X) && MathX.IsFinite(pet.Pos.Y), $"NaN：{pet}");
            if (until != null && until()) return;
        }
    }

    [Fact]
    public void WindowTopIsPlatformAndSidesAreWalls()
    {
        var (world, win) = OneWindow();
        var top = Assert.Single(world.Platforms, p => p.Kind == PlatformKind.Window);
        Assert.Equal(300, top.Top);
        Assert.Same(win, top.Window);
        Assert.Contains(world.Walls, w => w.Side == -1 && w.X == 500 && w.Top == 300 && w.Bottom == 620);
        Assert.Contains(world.Walls, w => w.Side == 1 && w.X == 900);

        // 最大化（頂邊貼著螢幕上緣、兩側貼齊螢幕）：不能站也不能爬
        var (w2, _) = OneWindow(new RectD(0, 0, 1280, 680));
        Assert.DoesNotContain(w2.Platforms, p => p.Kind == PlatformKind.Window);
        Assert.Empty(w2.Walls);

        // 最小化：全部消失
        world.UpdateWindow(1, win.Frame, visible: false);
        Assert.DoesNotContain(world.Platforms, p => p.Kind == PlatformKind.Window);
        Assert.Empty(world.Walls);
    }

    [Fact]
    public void CoveredPartsAreNotSurfaces()
    {
        var world = World.SingleScreen(1280, 720, 40);
        var front = new WindowSurface(2, new RectD(800, 200, 1100, 400));
        var back = new WindowSurface(1, new RectD(500, 300, 900, 620));
        var list = new List<WindowSurface> { front, back };
        WindowGeometry.Expose(list);
        world.SetWindows(list);
        // 後面視窗的頂邊被前面的蓋住 800..900
        var tops = world.Platforms.Where(p => p.Window == back).ToList();
        var seg = Assert.Single(tops);
        Assert.Equal(500, seg.Left);
        Assert.Equal(800, seg.Right);
        // 右側 300..400 被蓋住，只剩 400..620
        var right = Assert.Single(world.Walls, w => w.Window == back && w.Side == 1);
        Assert.Equal(400, right.Top);
    }

    [Fact]
    public void SamplesBecomeSegments()
    {
        var segs = WindowGeometry.FromSamples(new double[] { 0, 10, 20, 30, 40 }, new[] { true, true, false, true, true }, 50);
        Assert.Equal(new[] { (0.0, 15.0), (25.0, 50.0) }, segs);
    }

    [Theory]
    [MemberData(nameof(WalkingPetIds))]
    public void RidesAlongWhenWindowMoves(string id)
    {
        var (world, win) = OneWindow();
        var pet = MakePet(id, world);
        pet.Warp(new Vec2(700, 300));
        Assert.True(pet.Grounded);
        Assert.Same(win, pet.Ground!.Window);
        pet.Update(Dt);
        var before = pet.Pos;

        // 使用者拖著視窗往右上移動（分好幾格）
        for (int i = 1; i <= 10; i++)
        {
            world.UpdateWindow(1, new RectD(500 + i * 8, 300 - i * 5, 900 + i * 8, 620 - i * 5), true);
            pet.Update(Dt);
        }
        Assert.True(pet.Grounded, pet.ToString());
        Assert.Same(win, pet.Ground!.Window);
        Assert.Equal(250, pet.Pos.Y, 3);
        // 寵物自己可能也走了幾步，但大致跟著移動了 80px
        Assert.InRange(pet.Pos.X - before.X, 40, 120);
    }

    [Theory]
    [MemberData(nameof(WalkingPetIds))]
    public void ClimbsUpWindowSide(string id)
    {
        var (world, win) = OneWindow();
        var pet = MakePet(id, world);
        pet.PlaceOnFloor(380);
        pet.Brain.Run(pet, new ClimbWindowBehavior { Config = new BehaviorConfig { Name = "climbWindow", Weight = 1 } });
        bool clung = false;
        Run(pet, 60, () =>
        {
            clung |= pet.Clinging;
            return pet.Grounded && pet.Ground?.Window == win;
        });
        Assert.True(clung, $"{id} 沒有抓住牆");
        Assert.True(pet.Grounded && pet.Ground?.Window == win, $"{id} 沒有爬上視窗：{pet}");
        Assert.Equal(300, pet.Pos.Y, 3);
    }

    [Theory]
    [MemberData(nameof(WalkingPetIds))]
    public void FallsWhenWindowDisappearsWhileClimbing(string id)
    {
        var (world, win) = OneWindow();
        var pet = MakePet(id, world);
        pet.PlaceOnFloor(380);
        pet.Brain.Run(pet, new ClimbWindowBehavior { Config = new BehaviorConfig { Name = "climbWindow", Weight = 1 } });
        Run(pet, 30, () => pet.Clinging && pet.Pos.Y < 560);
        Assert.True(pet.Clinging, pet.ToString());
        world.UpdateWindow(1, win.Frame, visible: false); // 最小化
        Run(pet, 10, () => pet.Grounded);
        Assert.True(pet.Grounded, pet.ToString());
        Assert.Equal(680, pet.Pos.Y, 3);
    }

    [Theory]
    [MemberData(nameof(WalkingPetIds))]
    public void PeekingAtTheEdgeEndsSomewhereSafe(string id)
    {
        int fell = 0, stayed = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            var (world, win) = OneWindow();
            var pet = MakePet(id, world, seed);
            pet.Warp(new Vec2(700, 300));
            pet.Brain.Run(pet, new PeekEdgeBehavior { Config = new BehaviorConfig { Name = "peekEdge", Weight = 1 } });
            Run(pet, 40, () => pet.Brain.CurrentName != "peekEdge" && pet.Grounded && !pet.IsLanding);
            Run(pet, 4, () => pet.Grounded && !pet.IsLanding);
            Assert.True(pet.Grounded, $"{id} seed {seed}：{pet}");
            if (pet.Ground?.Window == win) stayed++; else fell++;
        }
        // 有時候退回來或爬回來，有時候掉下去
        Assert.True(stayed > 0 && fell > 0, $"{id} 留在上面 {stayed} 次、掉下去 {fell} 次");
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void ResidentGoesBackHome(string id)
    {
        var (world, win) = OneWindow();
        var pet = MakePet(id, world);
        pet.HomeKey = win.FolderKey;
        pet.PlaceOnFloor(150); // 離家很遠
        Assert.False(pet.AtHome());
        Run(pet, 60, () => pet.AtHome() && (pet.Grounded || pet.Def.Movement.Mode == MoveMode.Float));
        Assert.True(pet.AtHome(), $"{id} 沒有回家：{pet}");

        // 在家附近待一陣子：不會自己跑掉（掉下去也會再回來）
        int away = 0;
        for (double t = 0; t < 60; t += Dt)
        {
            pet.Update(Dt);
            if (!pet.AtHome()) away++;
        }
        Assert.True(away < 30 * 25, $"{id} 有 {away / 30.0:0} 秒不在家");
    }

    [Fact]
    public void HomeIncludesSubfolders()
    {
        var world = World.SingleScreen(1280, 720, 40);
        var sub = new WindowSurface(1, new RectD(100, 200, 500, 600)) { FolderPath = @"C:\Docs\報告" };
        var other = new WindowSurface(2, new RectD(600, 200, 1000, 600)) { FolderPath = @"C:\Docs2" };
        world.SetWindows(new[] { sub, other });
        var key = WindowSurface.KeyOf(@"c:\docs\");
        Assert.Equal(@"C:\DOCS", key);
        // 打開了家裡的子資料夾：還是在家；名字只是開頭一樣的資料夾不算
        Assert.Same(world.Windows[0], world.FindFolderWindow(key));
        // 剛好是家的視窗優先
        var exact = new WindowSurface(3, new RectD(300, 100, 700, 500)) { FolderPath = @"C:\Docs" };
        world.SetWindows(new[] { sub, other, exact });
        Assert.Equal(3, world.FindFolderWindow(key)!.Handle);
        // 整顆磁碟
        Assert.NotNull(world.FindFolderWindow(WindowSurface.KeyOf(@"C:\")));
        world.SetWindows(new[] { other });
        Assert.Null(world.FindFolderWindow(key));
    }

    [Fact]
    public void ResidentFollowsHomeWhenItMovesFar()
    {
        var (world, win) = OneWindow();
        var pet = MakePet("bobo", world);
        pet.HomeKey = win.FolderKey;
        pet.Warp(new Vec2(700, 300));
        Run(pet, 1);
        // 一下子把視窗移到螢幕另一邊（例如貼齊左半邊）
        world.UpdateWindow(1, new RectD(60, 120, 420, 520), true);
        Run(pet, 40, () => pet.AtHome() && pet.Grounded);
        Assert.True(pet.AtHome(), pet.ToString());
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void DroppedIntoFolderWindowMovesIn(string id)
    {
        var (world, win) = OneWindow();
        var pet = MakePet(id, world);
        pet.PlaceOnFloor(150);
        Run(pet, 1);
        // 使用者把寵物拖到視窗裡放開
        pet.BeginDrag(new Vec2(760, 450));
        for (int i = 0; i < 10; i++) { pet.DragTo(new Vec2(760, 450)); pet.Update(Dt); }
        Assert.True(pet.MoveInto(win.FolderKey, 760));
        Assert.False(pet.Dragged);
        Assert.True(pet.IsResident);
        Assert.True(pet.AtHome(), pet.ToString());
        Assert.InRange(pet.Pos.X, 700, 820);
        // 之後可能掉下去，但會自己回家
        Run(pet, 20);
        Run(pet, 60, () => pet.AtHome());
        Assert.True(pet.AtHome(), $"{id}：{pet}");

        // 家關起來再打開：直接出現在家裡
        world.UpdateWindow(1, win.Frame, visible: false);
        Assert.Null(pet.HomeWindow);
        world.UpdateWindow(1, new RectD(100, 200, 500, 600), visible: true);
        Assert.True(pet.ArriveHome());
        Assert.True(pet.AtHome(), pet.ToString());
        Run(pet, 5);

        // 搬回桌面
        Assert.False(pet.MoveInto(null));
        Assert.False(pet.IsResident);
        Assert.True(pet.AtHome()); // 沒有家 = 到哪裡都是家
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void ResidentWhoCameOutToCallGoesBackHomeWithAPoof(string id)
    {
        var (world, win) = OneWindow();
        var pet = MakePet(id, world);
        pet.PlaceOnFloor(150);
        Assert.True(pet.MoveInto(win.FolderKey, 760));
        // 家關著、出來叫過你了：開心一下、「啵」一聲消失
        world.UpdateWindow(1, win.Frame, visible: false);
        // App 每一格都會要牠回家（家不見了牠會先掉下去，落地時行為被打斷，再重新開始）
        pet.LeaveForHome();
        Assert.True(pet.LeavingForHome);
        for (double t = 0; t < 6 && !pet.LeftForHome; t += Dt)
        {
            pet.LeaveForHome();
            pet.Update(Dt);
        }
        Assert.True(pet.LeftForHome, $"{id}：{pet}");
        Run(pet, 1);
        Assert.True(pet.LeavingForHome, "消失之後停在最後一格");
        // 家打開：直接出現在家裡
        world.UpdateWindow(1, win.Frame, visible: true);
        Assert.True(pet.ArriveHome());
        Assert.False(pet.LeftForHome);
        Assert.False(pet.LeavingForHome);
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void WorkingPetGoesToItsJobWindowAndComesBackDown(string id)
    {
        // 終端機視窗（不是資料夾）
        var world = World.SingleScreen(1280, 720, 40);
        world.SetWindows(new[] { new WindowSurface(7, new RectD(500, 300, 900, 620)) { Title = "終端機" } });
        var win = world.Windows[0];
        var pet = MakePet(id, world);
        pet.PlaceOnFloor(150);
        Run(pet, 1);
        Assert.Null(pet.Station);

        pet.SetWorkWindow(7);
        pet.SetWork(JobState.Working, false);
        Assert.Same(win, pet.Station);
        Assert.False(pet.IsResident);
        Run(pet, 60, () => pet.AtStation());
        Assert.True(pet.AtStation(), $"{id} 沒有到工作的視窗上：{pet}");
        // 工作中一直待在上面（視窗移動也跟著）
        Run(pet, 20);
        world.UpdateWindow(7, new RectD(560, 260, 960, 580), true);
        Run(pet, 20);
        Run(pet, 30, () => pet.AtStation());
        Assert.True(pet.AtStation(), $"{id} 離開了工作的視窗：{pet}");

        // 視窗最小化：沒有地方可以去，在桌面上照常活動
        world.UpdateWindow(7, win.Frame, false);
        Assert.Null(pet.Station);
        Run(pet, 5);
        world.UpdateWindow(7, new RectD(560, 260, 960, 580), true);
        Run(pet, 60, () => pet.AtStation());
        Assert.True(pet.AtStation(), $"{id}：{pet}");

        // 工作結束：跳下來回到桌面
        pet.SetWorkWindow(0);
        pet.SetWork(null, true);
        Assert.Null(pet.Station);
        if (pet.Def.Movement.Mode == MoveMode.Float) { Run(pet, 10); return; }
        Run(pet, 60, () => pet.Grounded && pet.Ground?.Window == null);
        Assert.True(pet.Grounded && pet.Ground?.Window == null, $"{id} 工作結束後沒有下來：{pet}");
    }

    [Fact]
    public void CoveredWorkWindowDoesNotTrapThePet()
    {
        // 工作的視窗頂邊整個被別的視窗擋住：沒有地方站，照常在桌面上活動（不會卡在「要過去」）
        var world = World.SingleScreen(1280, 720, 40);
        world.SetWindows(new[] { new WindowSurface(7, new RectD(500, 300, 900, 620))
        {
            Title = "終端機",
            TopExposed = Array.Empty<(double, double)>(),
            LeftExposed = Array.Empty<(double, double)>(),
            RightExposed = Array.Empty<(double, double)>(),
        } });
        var pet = MakePet("spark", world);
        pet.PlaceOnFloor(150);
        Run(pet, 1);
        pet.SetWorkWindow(7);
        pet.SetWork(JobState.Working, false);
        Assert.False(HomeBehavior.ShouldStart(pet));
        var names = new HashSet<string?>();
        for (int i = 0; i < 600; i++) { pet.Update(Dt); names.Add(pet.Brain.CurrentName); }
        Assert.DoesNotContain("toWork", names);
        Assert.Contains("work", names);

        // 露出來了：過去
        world.SetWindows(new[] { new WindowSurface(7, new RectD(500, 300, 900, 620)) { Title = "終端機" } });
        Run(pet, 60, () => pet.AtStation());
        Assert.True(pet.AtStation(), pet.ToString());
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void SurvivesBusyWindowsAsResident(string id)
    {
        TestDesktop.SmokeTest(TestUtil.Library.Get(id)!, 120, resident: true);
    }

    [Fact]
    public void NewClipsExistAndPetsClimbAtSensibleSpeed()
    {
        foreach (var def in TestUtil.Library.Playable)
        {
            foreach (var clip in new[] { "climb", "hang", "pull_up", "edge_peek", "edge_panic", "nibble" })
                Assert.True(def.Clip(clip) != null, $"{def.Id} 缺少 {clip}");
            if (def.Movement.Mode == MoveMode.Float) continue;
            var pet = new Pet(def, World.SingleScreen(800, 600), 2, 1);
            Assert.InRange(pet.ClimbSpeed / 2, 8, 80);
        }
    }
}

using DesktopPet.Core.Definitions;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Tests;

/// <summary>打字時讓路（World.KeepClear）與活動範圍（Pet.Area）。</summary>
public class KeepClearTests
{
    public static IEnumerable<object[]> PetIds() => TestUtil.Library.Playable.Select(p => new object[] { p.Id });

    private const double Dt = 1 / 30.0;
    private static readonly RectD Screen = new(0, 0, 1280, 720);

    private static (World World, Pet Pet) Make(string id, double x, int seed = 7)
    {
        var world = World.SingleScreen(1280, 720, 40);
        var pet = new Pet(TestUtil.Library.Get(id)!, world, 2, seed);
        pet.PlaceOnFloor(x);
        return (world, pet);
    }

    private static void Run(Pet pet, double seconds, Action<double>? each = null)
    {
        for (double t = 0; t < seconds; t += Dt)
        {
            pet.Update(Dt);
            Assert.True(MathX.IsFinite(pet.Pos.X) && MathX.IsFinite(pet.Pos.Y), $"NaN：{pet}");
            each?.Invoke(t);
        }
    }

    /// <summary>腳下這一段的打字範圍（像聊天程式在工作列正上方的輸入列）。</summary>
    private static RectD ZoneAround(Pet pet, double halfWidth = 180)
        => new(pet.Pos.X - halfWidth, pet.Pos.Y - 70, pet.Pos.X + halfWidth, pet.Pos.Y + 10);

    // ───────── 打字的位置 → 範圍 ─────────

    [Fact]
    public void TrackerMergesNearbyTypingAndForgetsAfterAPause()
    {
        var t = new TypingTracker { Linger = 2 };
        Assert.False(t.Active);
        t.Typed(new RectD(100, 100, 200, 130), "a");
        t.Typed(new RectD(130, 100, 230, 130), "a"); // 插入點往右移
        Assert.Equal(new RectD(100, 100, 230, 130), t.Zone);
        t.Typed(new RectD(900, 500, 1000, 530), "b"); // 跳到很遠的地方 = 換成新的
        Assert.Equal(new RectD(900, 500, 1000, 530), t.Zone);
        Assert.Equal("b", t.Source);
        t.Update(1.5);
        Assert.True(t.Active);
        t.Update(0.6);
        Assert.False(t.Active);
        Assert.Null(t.Zone);
    }

    [Fact]
    public void TrackerDoesNotGrowForever()
    {
        var t = new TypingTracker { MaxWidth = 500 };
        for (int i = 0; i < 100; i++) t.Typed(RectD.FromXYWH(i * 20, 100, 100, 30), "x");
        Assert.True(t.Zone!.Value.Width <= 500, t.Zone.ToString());
    }

    [Fact]
    public void ZonePrefersTheCaretAndStaysInsideASmallField()
    {
        var caret = RectD.FromXYWH(400, 600, 1, 16);
        var field = new RectD(380, 592, 900, 622);
        var (zone, source) = TypingZone.From(caret, field, new Vec2(50, 50), Screen)!.Value;
        Assert.Contains("插入點", source);
        Assert.True(zone.Contains(caret.Left, caret.Top));
        Assert.True(zone.Left < caret.Left - 10);
        Assert.Equal(field.Right + 16, zone.Right); // 插入點右邊整段欄位都要讓開，但不超出欄位
        Assert.True(zone.Bottom <= field.Bottom + 16 + 0.01);

        // 整個編輯器那麼大的欄位不算：只用插入點附近
        var editor = new RectD(0, 40, 1280, 700);
        var (big, _) = TypingZone.From(caret, editor, null, Screen)!.Value;
        Assert.Equal(TypingZone.AroundCaret(caret), big);
        Assert.True(big.Width < 500);

        Assert.Equal("輸入欄位", TypingZone.From(null, field, null, Screen)!.Value.Source);
        Assert.Equal("最後點擊的位置", TypingZone.From(null, editor, new Vec2(300, 300), Screen)!.Value.Source);
        Assert.Null(TypingZone.From(null, editor, null, Screen));
        Assert.Null(TypingZone.From(RectD.FromXYWH(10, 10, 0, 0), null, null, Screen));
    }

    // ───────── 讓路 ─────────

    [Theory]
    [MemberData(nameof(PetIds))]
    public void PetInTheWayFadesAndMovesAside(string id)
    {
        var (world, pet) = Make(id, 640);
        Run(pet, 1);
        world.KeepClear = ZoneAround(pet);
        var zone = world.KeepClear.Value;
        pet.Update(Dt);
        Assert.True(pet.InTheWay);
        Assert.True(pet.MakingWay, pet.ToString());
        Run(pet, 0.4);
        Assert.True(pet.Fade < 0.6, $"沒有變淡：{pet.Fade}");

        Run(pet, 12);
        Assert.False(pet.InTheWay, $"12 秒後還擋在打字的地方：{pet}");
        Assert.False(pet.BodyAt(pet.Pos.X, pet.Pos.Y).Intersects(zone));

        world.KeepClear = null;
        Run(pet, 2);
        Assert.Equal(1, pet.Fade, 3);
    }

    /// <summary>打字的範圍還在時，旁邊的寵物照常活動，但不會走進去（跳、被丟進去的才會短暫進去，然後馬上離開）。</summary>
    [Theory]
    [MemberData(nameof(PetIds))]
    public void PetsDoNotWanderIntoTheZone(string id)
    {
        var (world, pet) = Make(id, 300, seed: 3);
        world.KeepClear = new RectD(500, 560, 900, 700);
        world.CursorKnown = true;
        world.Cursor = new Vec2(700, 640); // 滑鼠停在輸入框上：不要跟過去
        double inside = 0, total = 0;
        Run(pet, 90, t =>
        {
            total += Dt;
            if (pet.InTheWay) inside += Dt;
        });
        Assert.True(inside / total < 0.03, $"{id} 有 {inside:0.0} 秒擋在打字的地方");
    }

    [Fact]
    public void DraggedPetIsNotInTheWayButMovesAsideAfterLanding()
    {
        var (world, pet) = Make("bobo", 200);
        world.KeepClear = new RectD(500, 560, 900, 700);
        pet.BeginDrag(new Vec2(200, 600));
        for (int i = 0; i < 20; i++)
        {
            pet.DragTo(new Vec2(700, 640));
            pet.Update(Dt);
        }
        Assert.False(pet.InTheWay); // 拿著的時候不變淡
        pet.EndDrag(Vec2.Zero);
        Run(pet, 12);
        Assert.False(pet.InTheWay, pet.ToString());
    }

    [Fact]
    public void SleepingPetInFocusModeMovesAsideThenSleepsAgain()
    {
        var (world, pet) = Make("mochi", 640);
        pet.ForcedSleep = true;
        Run(pet, 3);
        Assert.True(pet.Asleep);
        world.KeepClear = ZoneAround(pet);
        Run(pet, 0.2);
        Assert.True(pet.MakingWay);
        Run(pet, 15);
        Assert.False(pet.InTheWay);
        Assert.Equal("sleep(dnd)", pet.Brain.CurrentName);
        Run(pet, 3);
        Assert.True(pet.Asleep, $"讓完路沒有繼續睡：{pet}");
    }

    [Fact]
    public void PetOnASmallIconInsideTheZoneHopsDown()
    {
        var world = World.SingleScreen(1280, 720, 40);
        world.SetIcons(new[]
        {
            new DesktopIcon { Name = "a", ItemRect = RectD.FromXYWH(600, 500, 80, 96), ImageRect = RectD.FromXYWH(612, 510, 48, 48) },
        });
        var pet = new Pet(TestUtil.Library.Get("sprout")!, world, 2, 5);
        var icon = world.Platforms.Single(p => p.Kind == PlatformKind.Icon);
        pet.StandOn(icon, icon.CenterX);
        world.KeepClear = new RectD(560, 400, 720, 600);
        Run(pet, 10);
        Assert.False(pet.InTheWay, pet.ToString());
    }

    // ───────── 活動範圍 ─────────

    [Theory]
    [MemberData(nameof(PetIds))]
    public void PetsGoBackToTheirAreaAndStayThere(string id)
    {
        var world = TestDesktop.MakeWorld(1280, 720, 12, 3, 2, windows: 2);
        var pet = new Pet(TestUtil.Library.Get(id)!, world, 2, 11);
        pet.PlaceOnFloor(200);
        var area = new Range2(800, 1200);
        pet.Area = area;
        Run(pet, 15);
        double slack = pet.HalfWidth;
        Assert.True(pet.Pos.X >= area.Min - slack && pet.Pos.X <= area.Max + slack, $"15 秒後還沒回到範圍裡：{pet}");

        double outside = 0, total = 0;
        Run(pet, 120, _ =>
        {
            total += Dt;
            if (pet.Pos.X < area.Min - slack || pet.Pos.X > area.Max + slack) outside += Dt;
        });
        Assert.True(outside / total < 0.03, $"{id} 有 {outside:0.0} 秒在範圍外");
    }

    [Fact]
    public void ActiveAreaIsClampedAndWidened()
    {
        var (world, pet) = Make("bobo", 640);
        pet.Area = new Range2(1200, 5000); // 超出螢幕
        var a = pet.ActiveArea!.Value;
        Assert.True(a.Max <= 1280 - pet.HalfWidth);
        pet.Area = new Range2(600, 602); // 太窄
        a = pet.ActiveArea!.Value;
        Assert.True(a.Max - a.Min >= pet.HalfWidth * 4 - 0.01);
        Assert.True(a.Min < 601 && a.Max > 601);
        pet.Area = new Range2(double.NaN, 3);
        Assert.Null(pet.ActiveArea);
    }

    [Fact]
    public void ResidentPetAtHomeIgnoresItsArea()
    {
        var world = World.SingleScreen(1280, 720, 40);
        world.SetWindows(new[] { new WindowSurface(1, new RectD(100, 300, 500, 620)) { Title = "文件", FolderPath = @"C:\Docs\" } });
        var pet = new Pet(TestUtil.Library.Get("bobo")!, world, 2, 3);
        pet.HomeKey = world.Windows[0].FolderKey;
        pet.Area = new Range2(900, 1200);
        Assert.Null(pet.ActiveArea);
        world.SetWindows(Array.Empty<WindowSurface>()); // 家關起來了：在桌面上照範圍活動
        Assert.NotNull(pet.ActiveArea);
    }

    [Fact]
    public void MakingWayCanLeaveTheAreaWhenThereIsNoOtherWay()
    {
        var (world, pet) = Make("spark", 640);
        pet.Area = new Range2(600, 700);
        Run(pet, 1);
        world.KeepClear = new RectD(500, 560, 800, 700); // 整個範圍都在打字的地方
        Run(pet, 10);
        Assert.False(pet.InTheWay, pet.ToString());
    }
}

using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Tests;

/// <summary>內建寵物的內容檢查：任何人（或 AI）改壞 pets/ 時這裡會失敗。</summary>
public class PetContentTests
{
    public static IEnumerable<object[]> PetIds() => TestUtil.Library.Playable.Select(p => new object[] { p.Id });

    [Fact]
    public void ShippedPetsHaveNoErrors()
    {
        var errors = TestUtil.Library.Diagnostics.Where(d => d.Severity == Severity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.True(TestUtil.Library.Playable.Count() >= 8);
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void HasCoreAnimations(string id)
    {
        var def = TestUtil.Library.Get(id)!;
        foreach (var clip in DefinitionParser.CoreClips)
            Assert.True(def.Clip(clip) != null, $"{id} 缺少 {clip}");
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void RendersInsideCanvas(string id)
    {
        var def = TestUtil.Library.Get(id)!;
        var world = World.SingleScreen(800, 600);
        var pet = new Pet(def, world, 1, 3);
        pet.PlaceOnFloor(400);
        var canvas = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
        for (int i = 0; i < 30; i++) pet.Update(1 / 30.0);
        pet.Render(canvas);
        var b = canvas.OpaqueBounds();
        Assert.NotNull(b);
        // 身體不能被畫布切掉：四邊至少留 1px
        Assert.True(b!.Value.X >= 1 && b.Value.Y >= 1, $"{id} 貼到畫布左/上緣");
        Assert.True(b.Value.X + b.Value.W <= canvas.Width - 1, $"{id} 貼到畫布右緣");
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void SurvivesLongSimulationOnBusyDesktop(string id)
    {
        var def = TestUtil.Library.Get(id)!;
        var world = World.SingleScreen(1280, 720, 40);
        var icons = new List<DesktopIcon>();
        for (int i = 0; i < 8; i++)
            icons.Add(new DesktopIcon
            {
                Name = "i" + i,
                ItemRect = RectD.FromXYWH(10, 10 + i * 80, 76, 76),
                ImageRect = RectD.FromXYWH(24, 14 + i * 80, 48, 48),
            });
        icons.Add(new DesktopIcon { Name = "lone", ItemRect = RectD.FromXYWH(700, 560, 76, 76), ImageRect = RectD.FromXYWH(714, 564, 48, 48) });
        world.SetIcons(icons);

        var pet = new Pet(def, world, 3, 42);
        pet.PlaceOnFloor(640);
        var canvas = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
        var rng = new Random(1);
        for (int step = 0; step < 30 * 120; step++)
        {
            double t = step / 30.0;
            world.Cursor = new Vec2(640 + Math.Sin(t * 0.7) * 500, 400 + Math.Cos(t * 1.3) * 250);
            world.CursorKnown = true;
            // 偶爾點一下、丟一下
            if (step % 600 == 300) pet.Click();
            if (step % 900 == 450)
            {
                pet.BeginDrag(new Vec2(300, 200));
                for (int k = 0; k < 10; k++) { pet.DragTo(new Vec2(300 + k * 20, 200)); pet.Update(1 / 30.0); }
                pet.EndDrag(new Vec2(rng.Next(-1500, 1500), -600));
            }
            pet.Update(1 / 30.0);
            if (step % 10 == 0) pet.Render(canvas);

            Assert.True(MathX.IsFinite(pet.Pos.X) && MathX.IsFinite(pet.Pos.Y), $"{id} 位置變成 NaN（t={t:0.0}）");
            Assert.InRange(pet.Pos.X, world.Bounds.Left - 1, world.Bounds.Right + 1);
            Assert.InRange(pet.Pos.Y, world.Bounds.Top - 1, world.Bounds.Bottom + 1);
        }
    }

    [Fact]
    public void DragAndThrowLandsOnFloor()
    {
        var def = TestUtil.Library.Get("bobo")!;
        var world = World.SingleScreen(1280, 720, 40);
        var pet = new Pet(def, world, 3, 1);
        pet.PlaceOnFloor(640);
        pet.BeginDrag(new Vec2(500, 200));
        for (int i = 0; i < 20; i++) { pet.DragTo(new Vec2(500, 200)); pet.Update(1 / 60.0); }
        Assert.False(pet.Grounded);
        pet.EndDrag(new Vec2(300, -200));
        for (int i = 0; i < 60 * 5 && !pet.Grounded; i++) pet.Update(1 / 60.0);
        Assert.True(pet.Grounded);
        Assert.Equal(680, pet.Pos.Y, 3);
    }

    [Fact]
    public void FocusModeSleeps()
    {
        var def = TestUtil.Library.Get("mochi")!;
        var pet = new Pet(def, World.SingleScreen(1280, 720), 3, 5);
        pet.PlaceOnFloor(640);
        pet.Update(1 / 30.0);
        pet.ForcedSleep = true;
        for (int i = 0; i < 90; i++) pet.Update(1 / 30.0);
        Assert.True(pet.Asleep);
        pet.ForcedSleep = false;
        for (int i = 0; i < 120; i++) pet.Update(1 / 30.0);
        Assert.False(pet.Asleep);
    }
}

public class ReactionTests
{
    [Fact]
    public void ReactWakesUpAndAttentionHoldsStill()
    {
        var def = TestUtil.Library.Get("bobo")!;
        var world = World.SingleScreen(800, 600);
        var pet = new Pet(def, world, 1, 5);
        pet.PlaceOnFloor(400);
        for (int i = 0; i < 30; i++) pet.Update(1 / 30.0);

        pet.Asleep = true;
        Assert.True(pet.React("received", "heart", "happy"));
        Assert.False(pet.Asleep);
        Assert.Equal("received", pet.Brain.CurrentName);

        pet.SetAttention(true);
        Assert.Equal("attention", pet.Brain.CurrentName);
        double x = pet.Pos.X;
        for (int i = 0; i < 90; i++) pet.Update(1 / 30.0);
        Assert.Equal("attention", pet.Brain.CurrentName);
        Assert.Equal(x, pet.Pos.X, 3);

        pet.SetAttention(false);
        for (int i = 0; i < 3; i++) pet.Update(1 / 30.0);
        Assert.NotEqual("attention", pet.Brain.CurrentName);

        pet.ForcedSleep = true;
        Assert.False(pet.React("received", null, "happy"));
    }

    [Fact]
    public void HeldPetsStopAndWaitThenCarryOn()
    {
        var def = TestUtil.Library.Get("bobo")!;
        var world = World.SingleScreen(800, 600);
        var pet = new Pet(def, world, 1, 5);
        pet.PlaceOnFloor(400);
        for (int i = 0; i < 30; i++) pet.Update(1 / 30.0);

        // 選到（滑鼠停在身上、開著選單或小卡）：停下來原地等
        pet.Brain.Run(pet, new WanderBehavior { Config = new BehaviorConfig { Name = "wander" } });
        for (int i = 0; i < 5; i++) pet.Update(1 / 30.0);
        int frames = 0;
        while (pet.IsBusyInAir && frames++ < 300) pet.Update(1 / 30.0);
        pet.SetHeld(true);
        for (int i = 0; i < 5 && pet.Brain.CurrentName != "held"; i++)
        {
            pet.Update(1 / 30.0);
            pet.SetHeld(true);
        }
        Assert.Equal("held", pet.Brain.CurrentName);
        double x = pet.Pos.X;
        for (int i = 0; i < 300; i++)
        {
            pet.SetHeld(true);
            pet.Update(1 / 30.0);
        }
        Assert.Equal("held", pet.Brain.CurrentName);
        Assert.Equal(x, pet.Pos.X, 3);

        // 被點了：開心一下，做完又回來等（不會被每一格的 SetHeld 打斷）
        pet.Click();
        Assert.Equal("clicked", pet.Brain.CurrentName);
        pet.SetHeld(true);
        Assert.Equal("clicked", pet.Brain.CurrentName);
        for (int i = 0; i < 300 && pet.Brain.CurrentName != "held"; i++)
        {
            pet.SetHeld(true);
            pet.Update(1 / 30.0);
        }
        Assert.Equal("held", pet.Brain.CurrentName);

        // 放開：繼續做自己的事
        pet.SetHeld(false);
        for (int i = 0; i < 3; i++) pet.Update(1 / 30.0);
        Assert.NotEqual("held", pet.Brain.CurrentName);

        // 睡著的不會被吵醒
        pet.Asleep = true;
        pet.Brain.Run(pet, new SleepBehavior { Config = new BehaviorConfig { Name = "sleep" } });
        pet.SetHeld(true);
        Assert.NotEqual("held", pet.Brain.CurrentName);
        pet.SetHeld(false);
    }
}

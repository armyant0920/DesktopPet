using DesktopPet.Core.Simulation;
using Xunit;

namespace DesktopPet.Core.Tests;

/// <summary>寵物不會因為某個行為出錯、或卡在某個狀態而停格。</summary>
public class RobustnessTests
{
    private const double Dt = 1 / 30.0;

    private sealed class Boom : Step
    {
        public override bool Update(Pet pet, double dt) => throw new InvalidOperationException("壞掉的步驟");
    }

    private sealed class BrokenBehavior : Behavior
    {
        public override string Name => "broken";
        public override IEnumerable<Step> Run(Pet pet)
        {
            yield return new Boom();
        }
    }

    private sealed class BrokenStop : Behavior
    {
        public override string Name => "brokenStop";
        public override IEnumerable<Step> Run(Pet pet)
        {
            yield return new IdleStep(30);
        }
        public override void OnStop(Pet pet) => throw new InvalidOperationException("收尾壞掉");
    }

    private static Pet MakePet(string id = "bobo")
    {
        var world = World.SingleScreen(1280, 720);
        var pet = new Pet(TestUtil.Library.Get(id)!, world, 2, 7);
        pet.PlaceOnFloor(640);
        world.SetPets(new[] { pet });
        for (int i = 0; i < 10; i++) pet.Update(Dt);
        return pet;
    }

    [Fact]
    public void ABehaviorThatThrowsIsStoppedAndThePetCarriesOn()
    {
        var pet = MakePet();
        pet.Brain.Run(pet, new BrokenBehavior());
        pet.Update(Dt); // 不會丟出來
        var err = pet.Brain.TakeError();
        Assert.NotNull(err);
        Assert.Contains("broken", err!.Value.Where);
        Assert.Null(pet.Brain.TakeError()); // 讀了就清掉
        Assert.NotEqual("broken", pet.Brain.CurrentName);
        // 之後照常挑別的事做
        string? seen = null;
        for (int i = 0; i < 300 && seen == null; i++)
        {
            pet.Update(Dt);
            seen = pet.Brain.CurrentName;
        }
        Assert.NotNull(seen);
    }

    [Fact]
    public void InterruptingABehaviorWhoseCleanupThrowsStillStopsIt()
    {
        var pet = MakePet();
        pet.Brain.Run(pet, new BrokenStop());
        pet.Update(Dt);
        Assert.Equal("brokenStop", pet.Brain.CurrentName);
        pet.Click(); // 打斷 → OnStop 丟出例外
        Assert.NotEqual("brokenStop", pet.Brain.CurrentName);
        Assert.NotNull(pet.Brain.TakeError());
        for (int i = 0; i < 30; i++) pet.Update(Dt);
    }

    [Fact]
    public void APetPutDownOnAPlatformWhileFallingDoesNotWaitForALandingForever()
    {
        foreach (var def in TestUtil.Library.Playable.Where(d => d.Movement.Mode != Definitions.MoveMode.Float))
        {
            var world = World.SingleScreen(1280, 720);
            var pet = new Pet(def, world, 2, 3);
            pet.PlaceOnFloor(640);
            world.SetPets(new[] { pet });
            // 從半空中放開：等落地之後才換下一件事
            pet.BeginDrag(new Vec2(640, 200));
            pet.Update(Dt);
            pet.EndDrag(Vec2.Zero);
            pet.Update(Dt);
            Assert.True(pet.IsBusyInAir, def.Id);
            // 還沒落地就被直接放到地板上（例如換了螢幕、換了大小）：沒有落地這件事
            pet.Warp(new Vec2(640, world.NearestFloor(640).Top));
            Assert.True(pet.Grounded, def.Id);
            string? next = null;
            for (int i = 0; i < 10 && next == null; i++)
            {
                pet.Update(Dt);
                next = pet.Brain.CurrentName;
            }
            Assert.True(next != null, $"{def.Id} 停住了");
        }
    }

    [Fact]
    public void ResidentWhoseFolderKeepsFlickeringStillGetsHome()
    {
        // 資料夾視窗在掃描結果裡時有時無（App 有等一下再走；這裡確認 Core 這邊被一直打斷也不會出錯）
        var world = TestDesktop.MakeWorld(1280, 720, 0, 1, 2, windows: 1);
        var home = world.Windows[0];
        var pet = new Pet(TestUtil.Library.Get("mochi")!, world, 2, 5) { HomeKey = home.FolderKey };
        pet.PlaceOnFloor(200);
        world.SetPets(new[] { pet });
        for (int i = 0; i < 600; i++)
        {
            bool open = i % 7 < 4;
            world.UpdateWindow(home.Handle, home.Frame, open);
            if (!open) pet.LeaveForHome();
            pet.Update(Dt);
            Assert.Null(pet.Brain.TakeError());
        }
        world.UpdateWindow(home.Handle, home.Frame, true);
        for (int i = 0; i < 30 * 30 && !pet.AtHome(); i++) pet.Update(Dt);
        Assert.True(pet.AtHome());
    }
}

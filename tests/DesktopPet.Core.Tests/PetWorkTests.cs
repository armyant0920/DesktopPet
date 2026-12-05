using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Tests;

/// <summary>寵物替你做事時的樣子：工作中不睡覺、需要你時走過來揮手、看過就停、完成／失敗有反應。</summary>
public class PetWorkTests
{
    private const double Dt = 1 / 30.0;

    public static IEnumerable<object[]> PetIds() => TestUtil.Library.Playable.Select(p => new object[] { p.Id });

    private static (World World, Pet Pet) Make(string id, double x = 300, int seed = 1)
    {
        var world = World.SingleScreen(1280, 720, 40);
        var pet = new Pet(TestUtil.Library.Get(id)!, world, 2, seed);
        pet.PlaceOnFloor(x);
        world.SetPets(new List<Pet> { pet });
        return (world, pet);
    }

    private static void Run(Pet pet, double seconds, Action? each = null)
    {
        for (double t = 0; t < seconds; t += Dt)
        {
            pet.Update(Dt);
            Assert.True(MathX.IsFinite(pet.Pos.X) && MathX.IsFinite(pet.Pos.Y), $"NaN：{pet}");
            each?.Invoke();
        }
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void WorkingPetsMostlyWorkAndNeverSleep(string id)
    {
        var (_, pet) = Make(id);
        Assert.NotNull(pet.Def.Clip("work"));
        Assert.NotNull(pet.Def.Clip("call"));
        pet.SetWork(JobState.Working, seen: false);
        double working = 0, total = 0;
        Run(pet, 180, () =>
        {
            Assert.False(pet.Asleep, $"{id} 工作中睡著了");
            total += Dt;
            if (pet.Brain.CurrentName == "work") working += Dt;
        });
        Assert.True(working / total > 0.5, $"{id} 只有 {working / total:P0} 的時間在工作");
    }

    [Theory]
    [MemberData(nameof(PetIds))]
    public void CallingPetsComeOverAndCallUntilSeen(string id)
    {
        var (world, pet) = Make(id, x: 200);
        world.CursorKnown = true;
        world.Cursor = new Vec2(1000, 600);
        Run(pet, 3);
        pet.SetWork(JobState.NeedsYou, seen: false);
        Run(pet, 0.1);
        Assert.Equal("call", pet.Brain.CurrentName);
        Assert.True(pet.Calling && pet.OnDuty);

        double calling = 0, total = 0;
        Run(pet, 120, () =>
        {
            Assert.False(pet.Asleep, $"{id} 叫你的時候睡著了");
            total += Dt;
            if (pet.Brain.CurrentName == "call") calling += Dt;
        });
        Assert.True(calling / total > 0.9, $"{id} 只有 {calling / total:P0} 的時間在叫你");
        // 往滑鼠靠近了，但不會整個跑過去
        Assert.True(pet.Pos.X > 200 + 150, $"{id} 沒有走近：x={pet.Pos.X}");
        Assert.True(pet.Pos.X < 1000, $"{id} 跑到滑鼠另一邊了：x={pet.Pos.X}");

        pet.SetWork(JobState.NeedsYou, seen: true);
        Assert.False(pet.Calling);
        Run(pet, 0.2);
        Assert.NotEqual("call", pet.Brain.CurrentName);
    }

    [Fact]
    public void DoneAndFailedReactOnceThenCalmDown()
    {
        var (_, pet) = Make("bobo");
        pet.SetWork(JobState.Working, seen: false);
        Run(pet, 2);
        Assert.Equal("work", pet.Brain.CurrentName);

        pet.SetWork(JobState.Done, seen: false);
        Assert.Equal("job_done", pet.Brain.CurrentName);
        Run(pet, 5);
        Assert.NotEqual("job_done", pet.Brain.CurrentName);
        Assert.False(pet.OnDuty);

        pet.SetWork(JobState.Failed, seen: false);
        Assert.Equal("job_failed", pet.Brain.CurrentName);
        // 同樣的狀態再送一次不會重複反應
        Run(pet, 5);
        pet.SetWork(JobState.Failed, seen: false);
        Assert.NotEqual("job_failed", pet.Brain.CurrentName);

        // 沒有工作了
        pet.SetWork(null, seen: false);
        Assert.Null(pet.Work);
        pet.SetWork(JobState.Idle, seen: false);
        Assert.Null(pet.Work);
    }

    [Fact]
    public void FocusModeIsNotDisturbedAndCallingResumesAfterwards()
    {
        var (_, pet) = Make("mochi");
        pet.ForcedSleep = true;
        Run(pet, 3);
        pet.SetWork(JobState.NeedsYou, seen: false);
        Run(pet, 2);
        Assert.Equal("sleep(dnd)", pet.Brain.CurrentName);

        // 專注模式結束：起床之後馬上來叫你
        pet.ForcedSleep = false;
        Run(pet, 6);
        Assert.Equal("call", pet.Brain.CurrentName);
    }

    [Fact]
    public void WorkStartWakesANappingPet()
    {
        var (_, pet) = Make("bobo");
        pet.Brain.Run(pet, new SleepBehavior { Config = new Definitions.BehaviorConfig { Name = "sleep" } });
        Run(pet, 3);
        Assert.True(pet.Asleep);
        pet.SetWork(JobState.Working, seen: false);
        Run(pet, 4);
        Assert.False(pet.Asleep);
        Run(pet, 4);
        Assert.Equal("work", pet.Brain.CurrentName);
    }
}

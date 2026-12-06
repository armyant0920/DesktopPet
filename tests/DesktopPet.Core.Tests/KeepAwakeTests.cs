using DesktopPet.Core.Features;
using DesktopPet.Core.Features.Flows;
using Xunit;

namespace DesktopPet.Core.Tests;

/// <summary>保持電腦醒著：什麼時候不讓 Windows 自己睡著。</summary>
public class KeepAwakeTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 18, 30, 0);

    private static FlowDefinition Flow(FlowTriggerKind kind, bool enabled = true, bool once = false) =>
        new() { Name = "f", Enabled = enabled, Once = once, Trigger = new FlowTrigger { Kind = kind } };

    [Fact]
    public void OnlyFlowsThatStartByThemselvesNeedTheMachine()
    {
        Assert.True(KeepAwake.NeedsMachine(Flow(FlowTriggerKind.Schedule), null));
        Assert.True(KeepAwake.NeedsMachine(Flow(FlowTriggerKind.Folder), new FlowState()));
        Assert.False(KeepAwake.NeedsMachine(Flow(FlowTriggerKind.Schedule, enabled: false), null));
        foreach (var k in new[] { FlowTriggerKind.Manual, FlowTriggerKind.Files, FlowTriggerKind.Startup, FlowTriggerKind.AfterFlow })
            Assert.False(KeepAwake.NeedsMachine(Flow(k), null));

        // 一次性的流程做完了就不用再等
        var once = Flow(FlowTriggerKind.Schedule, once: true);
        Assert.True(KeepAwake.NeedsMachine(once, new FlowState()));
        Assert.False(KeepAwake.NeedsMachine(once, new FlowState { Finished = true }));
    }

    [Fact]
    public void FlowsModeKeepsAwakeWhileFlowsWaitOrRun()
    {
        var none = KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Flows }, Now);
        Assert.False(none.Awake);

        var waiting = KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Flows, Waiting = 2 }, Now);
        Assert.True(waiting.Awake);
        Assert.Contains("2 個", waiting.Why);

        var running = KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Flows, Running = 1 }, Now);
        Assert.True(running.Awake);

        // 原因不會因為流程開始、結束而一直換
        var both = KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Flows, Waiting = 2, Running = 1 }, Now);
        Assert.Equal(waiting.Why, both.Why);
    }

    [Fact]
    public void OffAndAlways()
    {
        Assert.False(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Off, Waiting = 3, Running = 1 }, Now).Awake);
        Assert.True(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Always }, Now).Awake);
    }

    [Fact]
    public void BatteryFollowsWindowsUnlessAsked()
    {
        var battery = new KeepAwakeInput { Mode = KeepAwakeMode.Always, OnBattery = true };
        Assert.False(KeepAwake.Decide(battery, Now).Awake);
        Assert.Contains("電池", KeepAwake.Decide(battery, Now).Why);
        Assert.True(KeepAwake.Decide(battery with { OnBatteryToo = true }, Now).Awake);
        Assert.False(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Flows, Waiting = 1, OnBattery = true }, Now).Awake);
    }

    [Fact]
    public void TemporaryWinsUntilItEnds()
    {
        var until = Now.AddHours(1);
        var off = new KeepAwakeInput { Mode = KeepAwakeMode.Off, Until = until, OnBattery = true };
        var d = KeepAwake.Decide(off, Now);
        Assert.True(d.Awake);
        Assert.Contains("19:30", d.Why);

        // 時間到了就回到平常的設定
        Assert.False(KeepAwake.Decide(off, until).Awake);
        Assert.False(KeepAwake.Decide(off, until.AddMinutes(5)).Awake);
    }

    [Fact]
    public void DisplayOnlyWhileAwake()
    {
        Assert.True(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Always, Display = true }, Now).Display);
        Assert.False(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Always }, Now).Display);
        Assert.False(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Flows, Display = true }, Now).Display);
        Assert.False(KeepAwake.Decide(new KeepAwakeInput { Mode = KeepAwakeMode.Off, Display = true }, Now).Display);
    }

    [Fact]
    public void NextMorningAndWhen()
    {
        Assert.Equal(new DateTime(2026, 12, 7, 9, 0, 0), KeepAwake.NextMorning(Now));
        Assert.Equal(new DateTime(2026, 12, 6, 9, 0, 0), KeepAwake.NextMorning(new DateTime(2026, 12, 6, 2, 15, 0)));
        Assert.Equal(new DateTime(2026, 12, 7, 9, 0, 0), KeepAwake.NextMorning(new DateTime(2026, 12, 6, 9, 0, 0)));
        Assert.Equal(new DateTime(2027, 1, 1, 9, 0, 0), KeepAwake.NextMorning(new DateTime(2026, 12, 31, 23, 0, 0)));

        Assert.Equal("19:30", KeepAwake.When(Now.AddHours(1), Now));
        Assert.Equal("明天 09:00", KeepAwake.When(KeepAwake.NextMorning(Now), Now));
        Assert.Equal("12/24 09:00", KeepAwake.When(new DateTime(2026, 12, 24, 9, 0, 0), Now));
    }

    [Fact]
    public void ParseAndName()
    {
        foreach (var m in Enum.GetValues<KeepAwakeMode>())
            Assert.Equal(m, KeepAwake.Parse(KeepAwake.Name(m)));
        Assert.Equal(KeepAwakeMode.Flows, KeepAwake.Parse(null));
        Assert.Equal(KeepAwakeMode.Flows, KeepAwake.Parse("???"));
        Assert.Equal(KeepAwakeMode.Always, KeepAwake.Parse(" Always "));
    }
}

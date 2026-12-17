using DesktopPet.Core.Features.Memory;
using DesktopPet.Core.Features.Panel;
using Xunit;

namespace DesktopPet.Core.Tests;

/// <summary>記憶體：程式分組、什麼時候叫你、哪些程式可以結束。</summary>
public class MemoryTests
{
    private const int Self = 9000;
    private const long MB = 1024 * 1024, GB = 1024 * MB;
    private static readonly DateTime T0 = new(2026, 12, 17, 9, 0, 0);

    private static ProcessSample P(int pid, string name, long bytes, string? path = null, bool mine = true, int windows = 0, string? desc = null, bool exact = true, bool critical = false)
        => new() { Pid = pid, Name = name, Bytes = bytes, Path = path, Mine = mine, Windows = windows, Description = desc, Exact = exact, Critical = critical };

    // ───────── 分組 ─────────

    [Fact]
    public void ProcessesOfOneProgramBecomeOneRow()
    {
        const string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        var list = new List<ProcessSample>();
        for (int i = 0; i < 87; i++) list.Add(P(100 + i, "chrome", 100 * MB, chrome, windows: i == 0 ? 2 : 0, desc: "Google Chrome"));
        list.Add(P(50, "svchost", 20 * MB, mine: false));
        list.Add(P(51, "svchost", 30 * MB, mine: false, exact: false));
        list.Add(P(60, "steam", 400 * MB, @"C:\Steam\steam.exe"));

        var groups = MemoryGroups.Group(list, Self);
        Assert.Equal(3, groups.Count);
        var c = groups[0];
        Assert.Equal("Google Chrome", c.Title);
        Assert.Equal(87, c.Processes.Count);
        Assert.Equal(87 * 100 * MB, c.Bytes);
        Assert.Equal(2, c.Windows);
        Assert.Equal(MemoryGroups.KeyOf(list[0]), c.Key);
        Assert.Equal("steam", groups[1].Title); // 沒有描述用行程名稱
        var svc = groups[2];
        Assert.Equal(2, svc.Processes.Count);
        Assert.False(svc.Exact);
        Assert.NotNull(svc.WhyNot);
        Assert.Empty(svc.Endable);
    }

    [Fact]
    public void SameNameInDifferentFoldersIsTwoPrograms()
    {
        var groups = MemoryGroups.Group(new[]
        {
            P(1, "python", 10 * MB, @"C:\Python311\python.exe"),
            P(2, "python", 20 * MB, @"C:\Python312\python.exe"),
            P(3, "python", 30 * MB, @"c:\python312\PYTHON.EXE"),
        }, Self);
        Assert.Equal(2, groups.Count);
        Assert.Equal(50 * MB, groups[0].Bytes);
    }

    [Fact]
    public void SummaryNamesTheBiggest()
    {
        var s = new MemoryStatus(Total: 24 * GB, Available: 3 * GB);
        Assert.Equal(87.5, s.Percent, 3);
        var groups = MemoryGroups.Group(new[] { P(1, "chrome", 10 * GB + 200 * MB, desc: "Google Chrome") }, Self);
        Assert.Equal("記憶體用了 88%，最多的是 Google Chrome（10.2 GB）", MemoryGroups.Summary(s, groups));
        Assert.Contains("Google Chrome：10.2 GB", MemoryGroups.Detail(s, groups));
    }

    [Theory]
    [InlineData(632 * MB, "632 MB")]
    [InlineData(11 * GB + 700 * MB, "11.7 GB")]
    [InlineData(512 * 1024, "512 KB")]
    [InlineData(-5, "0 KB")]
    public void SizesAreReadable(long bytes, string text) => Assert.Equal(text, MemoryText.Size(bytes));

    // ───────── 能不能結束 ─────────

    [Fact]
    public void OnlyYourOwnNonSystemProgramsCanBeEnded()
    {
        Assert.True(EndPolicy.CanEnd(P(1, "chrome", 1), Self));
        Assert.True(EndPolicy.CanEnd(P(2, "DesktopPet", 1), Self)); // 殘留的另一個 DesktopPet
        Assert.False(EndPolicy.CanEnd(P(Self, "DesktopPet", 1), Self));
        Assert.False(EndPolicy.CanEnd(P(3, "explorer", 1), Self)); // 自己的使用者，但桌面要用
        Assert.False(EndPolicy.CanEnd(P(4, "dwm", 1), Self));
        Assert.False(EndPolicy.CanEnd(P(5, "SVCHOST", 1), Self));
        Assert.False(EndPolicy.CanEnd(P(6, "MsMpEng", 1, mine: false), Self));
        Assert.False(EndPolicy.CanEnd(P(7, "something", 1, mine: false), Self)); // 別的使用者、讀不到
        Assert.False(EndPolicy.CanEnd(P(8, "mystery", 1, critical: true), Self));
        Assert.False(EndPolicy.CanEnd(P(4, "anything", 1), Self)); // System
    }

    [Fact]
    public void EndingAGroupSkipsWhatCannotBeEnded()
    {
        var groups = MemoryGroups.Group(new[]
        {
            P(1, "DesktopPet", 100 * MB, @"C:\Apps\DesktopPet.exe"),
            P(Self, "DesktopPet", 100 * MB, @"C:\Apps\DesktopPet.exe"),
        }, Self);
        var g = Assert.Single(groups);
        Assert.Null(g.WhyNot);
        Assert.Equal(new[] { 1 }, g.Endable.Select(p => p.Pid));
        Assert.Equal(100 * MB, g.EndableBytes);
    }

    // ───────── 什麼時候叫你 ─────────

    private static readonly MemoryAlertOptions Opts = new();

    [Fact]
    public void ShortSpikesDoNotCall()
    {
        var a = new MemoryAlert();
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0, Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0.AddSeconds(20), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(80, T0.AddSeconds(25), Opts)); // 掉回門檻下：重新算
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0.AddSeconds(30), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0.AddSeconds(55), Opts));
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddSeconds(60), Opts));
        Assert.True(a.Active);
    }

    [Fact]
    public void CallsAgainOnlyAfterCooldownOrWhenUrgent()
    {
        var a = new MemoryAlert();
        a.Update(88, T0, Opts);
        Assert.Equal(MemoryAlertAction.Raise, a.Update(88, T0.AddSeconds(30), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(88, T0.AddMinutes(10), Opts));
        // 衝過 95%：不管冷卻再叫一次，但只叫一次
        Assert.Equal(MemoryAlertAction.Raise, a.Update(96, T0.AddMinutes(11), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(97, T0.AddMinutes(12), Opts));
        // 一直很高：冷卻過了再叫
        Assert.Equal(MemoryAlertAction.Raise, a.Update(88, T0.AddMinutes(42), Opts));
    }

    [Fact]
    public void DroppingWellBelowClearsAndRearms()
    {
        var a = new MemoryAlert();
        a.Update(90, T0, Opts);
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddSeconds(30), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(82, T0.AddMinutes(1), Opts)); // 還沒低過 80%
        Assert.Equal(MemoryAlertAction.Clear, a.Update(79, T0.AddMinutes(2), Opts));
        Assert.False(a.Active);
        Assert.Equal(MemoryAlertAction.None, a.Update(79, T0.AddMinutes(3), Opts));
        // 重新計算：再升上來，持續 30 秒就叫（不用等冷卻）
        a.Update(90, T0.AddMinutes(4), Opts);
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddMinutes(4).AddSeconds(30), Opts));
    }

    [Fact]
    public void QuietTimeWaitsAndDisabledNeverCalls()
    {
        var a = new MemoryAlert();
        a.Update(90, T0, Opts, quiet: true);
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0.AddMinutes(5), Opts, quiet: true));
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddMinutes(6), Opts, quiet: false));

        var off = new MemoryAlert();
        var disabled = Opts with { Enabled = false };
        off.Update(99, T0, disabled);
        Assert.Equal(MemoryAlertAction.None, off.Update(99, T0.AddHours(1), disabled));
    }

    // ───────── 面板的要求 ─────────

    [Fact]
    public void PanelMemoryCommandsAreChecked()
    {
        Assert.Equal("memEnd", PanelProtocol.Parse("""{"cmd":"memEnd","key":"c:\\chrome.exe"}""")?.Name);
        Assert.Null(PanelProtocol.Parse("""{"cmd":"memEnd"}"""));
        Assert.Equal("1234", PanelProtocol.Parse("""{"cmd":"memEndPid","key":"1234"}""")?.Key);
        Assert.Null(PanelProtocol.Parse("""{"cmd":"memEndPid","key":"-1"}"""));
        Assert.Null(PanelProtocol.Parse("""{"cmd":"memEndPid","key":"12; del"}"""));
        Assert.Equal("85", PanelProtocol.Parse("""{"cmd":"memAlert","arg":"85"}""")?.Arg);
    }
}

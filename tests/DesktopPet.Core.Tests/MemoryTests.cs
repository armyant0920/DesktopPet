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
        Assert.False(a.Repeat);
        // 在 90～95% 上下跳：同一次很高裡不會因為又衝過 95% 再叫
        Assert.Equal(MemoryAlertAction.None, a.Update(88, T0.AddMinutes(20), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(96, T0.AddMinutes(25), Opts));
        // 一直很高：冷卻過了再提一次（再提醒：App 只顯示對話框）
        Assert.Equal(MemoryAlertAction.Raise, a.Update(88, T0.AddMinutes(42), Opts));
        Assert.True(a.Repeat);
    }

    [Fact]
    public void MutedUntilItComesDown()
    {
        var a = new MemoryAlert();
        a.Update(90, T0, Opts);
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddSeconds(30), Opts));
        a.Mute();
        // 降下來之前都不叫，連 95% 也不叫
        Assert.Equal(MemoryAlertAction.None, a.Update(97, T0.AddMinutes(20), Opts));
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0.AddHours(5), Opts));
        Assert.Equal(MemoryAlertAction.Clear, a.Update(70, T0.AddHours(6), Opts));
        Assert.False(a.Muted);
        a.Update(90, T0.AddHours(7), Opts);
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddHours(7).AddSeconds(30), Opts));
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
        // 重新計算：再升上來是新的一次，但離上次叫你不到 10 分鐘先不叫（在門檻附近上上下下時不會一直叫）
        a.Update(90, T0.AddMinutes(4), Opts);
        Assert.Equal(MemoryAlertAction.None, a.Update(90, T0.AddMinutes(4).AddSeconds(30), Opts));
        Assert.Equal(MemoryAlertAction.Raise, a.Update(90, T0.AddMinutes(10).AddSeconds(30), Opts));
        Assert.False(a.Repeat);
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
        Assert.Equal("chrome.exe", PanelProtocol.Parse("""{"cmd":"processes","arg":"chrome.exe"}""")?.Arg);
        Assert.Equal("processes", PanelProtocol.Parse("""{"cmd":"processes"}""")?.Name);
        // 面板不能結束任何程式：結束只在「程式與連接埠」視窗裡、由你確認
        Assert.Null(PanelProtocol.Parse("""{"cmd":"memEnd","key":"c:\\chrome.exe"}"""));
        Assert.Null(PanelProtocol.Parse("""{"cmd":"kill","key":"1234"}"""));
        Assert.Equal("85", PanelProtocol.Parse("""{"cmd":"memAlert","arg":"85"}""")?.Arg);
    }

    // ───────── 程式與連接埠：搜尋、篩選、順序 ─────────

    private static ProcessSample Q(int pid, string name, int[]? ports = null, string? title = null, string? cmd = null, bool mine = true, int parent = 0, long started = 0)
        => new()
        {
            Pid = pid, Name = name, Mine = mine, WindowTitle = title, CommandLine = cmd, ParentPid = parent, Started = started,
            Ports = (ports ?? Array.Empty<int>()).Select(n => new PortUse("TCP", n, "0.0.0.0")).ToList(),
        };

    private static readonly ProcessSample[] Sample =
    {
        Q(100, "devenv", title: "Shop - Microsoft Visual Studio"),
        Q(101, "devenv", title: "Billing - Microsoft Visual Studio"),
        Q(5000, "dotnet", ports: new[] { 7001 }, cmd: "dotnet run --project Shop.Api"),
        Q(200, "node", ports: new[] { 5000, 5001 }, cmd: "node server.js"),
        Q(300, "svchost", ports: new[] { 135 }, mine: false),
    };

    private static int[] Find(string q, ProcessFilter f = ProcessFilter.All)
        => ProcessQuery.Apply(Sample, f, ProcessQuery.Parse(q)).Select(p => p.Pid).ToArray();

    [Fact]
    public void SearchFindsByNameTitleCommandLineAndPort()
    {
        Assert.Equal(new[] { 100, 101 }, Find("DEVENV.EXE"));
        Assert.Equal(new[] { 101 }, Find("billing"));
        Assert.Equal(new[] { 5000 }, Find("shop.api"));
        Assert.Equal(new[] { 100, 5000 }, Find("shop"));
        // 數字 = PID 或連接埠
        Assert.Equal(new[] { 5000, 200 }, Find("5000"));
        Assert.Equal(new[] { 200 }, Find(":5000"));
        Assert.Equal(new[] { 200 }, Find("port:5000"));
        Assert.Equal(new[] { 5000 }, Find("pid:5000"));
        // 每個字都要符合
        Assert.Equal(new[] { 5000 }, Find("dotnet 7001"));
        Assert.Empty(Find("node 7001"));
        Assert.Equal(5, Find("   ").Length);
    }

    [Fact]
    public void FiltersMineAndPorts()
    {
        Assert.Equal(new[] { 100, 101, 5000, 200 }, Find("", ProcessFilter.Mine));
        Assert.Equal(new[] { 5000, 200, 300 }, Find("", ProcessFilter.Ports));
        Assert.Equal(new[] { 135 }, Sample.Where(p => Find("135").Contains(p.Pid)).SelectMany(p => p.Ports).Select(u => u.Port));
    }

    [Fact]
    public void ChildrenAreFoundButNotReusedPids()
    {
        var all = new[]
        {
            Q(1, "dotnet", started: 100),
            Q(2, "child", parent: 1, started: 110),
            Q(3, "grandchild", parent: 2, started: 120),
            Q(4, "old", parent: 1, started: 50), // 比上層早：pid 1 被重複使用之前的子行程
            Q(5, "other", parent: 9, started: 130),
        };
        Assert.Equal(new[] { 3, 2 }, ProcessFamily.Descendants(all, 1).Select(p => p.Pid));
        Assert.Empty(ProcessFamily.Descendants(all, 42));
    }

    [Fact]
    public void FrozenOrderDoesNotJump()
    {
        Comparison<ProcessSample> byPid = (a, b) => a.Pid.CompareTo(b.Pid);
        var o = new StableOrder();
        o.Update(new[] { Q(3, "c"), Q(1, "a"), Q(2, "b") }, byPid, frozen: false);
        Assert.Equal(new[] { 1, 2, 3 }, o.Rows.Select(r => r.Sample.Pid));

        // 凍結：2 結束了（變灰、留在原位），0 是新的（接在最後），1 的數字更新但位置不動
        o.Update(new[] { Q(3, "c"), Q(1, "a", title: "new"), Q(0, "z") }, byPid, frozen: true);
        Assert.Equal(new[] { 1, 2, 3, 0 }, o.Rows.Select(r => r.Sample.Pid));
        Assert.True(o.Rows[1].Gone);
        Assert.Equal("new", o.Rows[0].Sample.WindowTitle);

        // 解凍：重新排序，結束的拿掉
        o.Update(new[] { Q(3, "c"), Q(1, "a"), Q(0, "z") }, byPid, frozen: false);
        Assert.Equal(new[] { 0, 1, 3 }, o.Rows.Select(r => r.Sample.Pid));
        Assert.DoesNotContain(o.Rows, r => r.Gone);
    }
}


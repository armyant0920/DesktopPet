using System.Text.Json.Nodes;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Notes;
using DesktopPet.Core.Features.Panel;

namespace DesktopPet.Core.Tests;

/// <summary>系統匣控制面板的訊息：面板只能送「按了哪個按鈕」，看不懂的一律不理。</summary>
public class PanelTests
{
    [Fact]
    public void OnlyKnownCommandsAreAccepted()
    {
        Assert.Equal(new PanelCommand("toggleFocus"), PanelProtocol.Parse("{\"cmd\":\"toggleFocus\"}"));
        Assert.Equal(new PanelCommand("jobAction", "claude:a", "切過去"), PanelProtocol.Parse("{\"cmd\":\"jobAction\",\"key\":\"claude:a\",\"arg\":\"切過去\"}"));
        Assert.Equal(new PanelCommand("keepAwake", null, "always"), PanelProtocol.Parse("{\"cmd\":\"keepAwake\",\"arg\":\"always\"}"));

        // 不認識的要求、不是 JSON、不是物件、名字不是字串：不理
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"run\",\"arg\":\"del /s C:\\\\\"}"));
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"Quit\"}"));
        Assert.Null(PanelProtocol.Parse("not json"));
        Assert.Null(PanelProtocol.Parse("[\"toggleFocus\"]"));
        Assert.Null(PanelProtocol.Parse("{\"cmd\":1}"));
        Assert.Null(PanelProtocol.Parse(null));
        // 工作的要求一定要有 key；按鈕一定要有字
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"open\"}"));
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"jobAction\",\"key\":\"claude:a\"}"));
        // 太長的參數
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"open\",\"key\":\"" + new string('a', PanelProtocol.MaxKey + 1) + "\"}"));
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"jobAction\",\"key\":\"k\",\"arg\":\"" + new string('a', PanelProtocol.MaxArg + 1) + "\"}"));
    }

    [Fact]
    public void NoteCommandsCarryTextButOnlyWhereTheyShould()
    {
        var text = new string('記', 3000);
        Assert.Equal(new PanelCommand("noteAdd", null, text), PanelProtocol.Parse("{\"cmd\":\"noteAdd\",\"arg\":\"" + text + "\"}"));
        Assert.Equal(new PanelCommand("noteText", "abc", text), PanelProtocol.Parse("{\"cmd\":\"noteText\",\"key\":\"abc\",\"arg\":\"" + text + "\"}"));
        // 太長的便利貼、其他要求的長參數：不理
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"noteAdd\",\"arg\":\"" + new string('記', NoteStore.MaxText + 1) + "\"}"));
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"noteDue\",\"key\":\"abc\",\"arg\":\"" + text + "\"}"));
        // 改一張便利貼一定要說是哪一張
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"noteDelete\"}"));
        Assert.Null(PanelProtocol.Parse("{\"cmd\":\"noteText\",\"arg\":\"x\"}"));
        Assert.Equal(new PanelCommand("noteUndo"), PanelProtocol.Parse("{\"cmd\":\"noteUndo\"}"));

        Assert.Equal((new DateTime(2026, 12, 23, 9, 0, 0), NoteRepeat.Daily), PanelProtocol.ParseDue("2026-12-23T09:00|daily"));
        Assert.Equal((new DateTime(2026, 12, 23, 9, 0, 0), NoteRepeat.None), PanelProtocol.ParseDue("2026-12-23T09:00"));
        Assert.Equal(((DateTime?)null, NoteRepeat.None), PanelProtocol.ParseDue(""));
        Assert.Null(PanelProtocol.ParseDue("明天"));
        Assert.Null(PanelProtocol.ParseDue("2026-12-23T09:00|3"));
        Assert.Null(PanelProtocol.ParseDue("2026-12-23T09:00|yearly"));
    }

    [Fact]
    public void NotesBecomePlainData()
    {
        var now = new DateTime(2026, 12, 22, 10, 0, 0);
        var n = new Note { Text = "<b>交報表</b>", Color = "blue", Sticky = new NoteSticky() };
        NoteSchedule.SetDue(n, new DateTime(2026, 12, 23, 9, 0, 0), NoteRepeat.None, now);
        var o = PanelProtocol.NoteJson(n, now, "麻糬", calling: false);
        Assert.Equal("<b>交報表</b>", (string?)o["text"]);
        Assert.Equal("明天 09:00", (string?)o["when"]);
        Assert.Equal("2026-12-23T09:00", (string?)o["due"]);
        Assert.Equal("none", (string?)o["repeatKind"]);
        Assert.Equal("#CFE4FF", (string?)o["back"]);
        Assert.True((bool)o["stuck"]!);
        Assert.False((bool)o["overdue"]!);
        Assert.Null(PanelProtocol.NoteJson(new Note { Text = "x" }, now, null, false)["when"]);
    }

    [Fact]
    public void JobsWaitingForYouComeFirst()
    {
        var now = new DateTime(2026, 12, 10, 9, 0, 0);
        var clock = now;
        var b = new JobBoard { Clock = () => clock };
        b.AddWorker(1, true);
        b.AddWorker(2, true);
        b.AddWorker(3, true);
        b.AddWorker(4, true);
        b.Apply(new JobSignal("signal:old", JobKind.Signal, JobState.Done) { Text = "舊的" });
        b.Acknowledge("signal:old");
        clock = clock.AddMinutes(1);
        b.Apply(new JobSignal("signal:busy", JobKind.Signal, JobState.Working));
        clock = clock.AddMinutes(1);
        b.Apply(new JobSignal("signal:ask", JobKind.Signal, JobState.NeedsYou));
        clock = clock.AddMinutes(1);
        b.Apply(new JobSignal("signal:gone", JobKind.Signal, JobState.Working));
        b.Apply(new JobSignal("signal:gone", JobKind.Signal, null) { Ended = true });

        var order = PanelProtocol.Order(b.Jobs).Select(j => j.Key).ToList();
        Assert.Equal(new[] { "signal:ask", "signal:busy", "signal:old" }, order);
    }

    [Fact]
    public void JobsBecomePlainData()
    {
        var now = new DateTime(2026, 12, 10, 9, 0, 0);
        var b = new JobBoard { Clock = () => now };
        b.AddWorker(1, true);
        var j = b.Apply(new JobSignal("claude:a", JobKind.ClaudeCode, JobState.Done)
        {
            Title = "ERPAgent", Text = "<b>做完了</b>", Detail = "回覆\n第二行",
        })!;
        var o = PanelProtocol.JobJson(j, "波波", "data:image/png;base64,AAA", new[] { "切過去", "拿掉這份工作" }, "Claude Code", now.AddMinutes(3));
        Assert.Equal("claude:a", (string?)o["key"]);
        Assert.Equal("done", (string?)o["state"]);
        Assert.Equal("完成", (string?)o["stateName"]);
        // 文字原封不動（面板用 textContent 顯示，不會變成 HTML）
        Assert.Equal("<b>做完了</b>", (string?)o["text"]);
        Assert.True((bool)o["pending"]!);
        Assert.False((bool)o["seen"]!);
        Assert.Equal("3 分鐘前", (string?)o["since"]);
        Assert.Equal("波波", (string?)o["pet"]);
        Assert.Equal(new[] { "切過去", "拿掉這份工作" }, ((JsonArray)o["actions"]!).Select(a => (string?)a));
        Assert.Single((JsonArray)o["history"]!);
        Assert.Null(o["progress"]); // 沒有回報進度就不顯示進度條

        b.Acknowledge(j.Key);
        o = PanelProtocol.JobJson(j, null, null, Array.Empty<string>(), "Claude Code", now);
        Assert.True((bool)o["seen"]!);
        Assert.False((bool)o["pending"]!);
        Assert.Null(o["pet"]);
    }
}

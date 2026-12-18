using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DesktopPet.Core.Features.Jobs;
using Xunit;

namespace DesktopPet.Core.Tests;

public class JobTests
{
    private static JsonObject Hook(string ev, string session = "s1", string cwd = @"C:\work\my-app", params (string Key, JsonNode? Value)[] extra)
    {
        var o = new JsonObject
        {
            ["session_id"] = session,
            ["transcript_path"] = "/tmp/t.jsonl",
            ["cwd"] = cwd,
            ["hook_event_name"] = ev,
        };
        foreach (var (k, v) in extra) o[k] = v;
        return o;
    }

    // ───────── Claude Code hooks ─────────

    [Fact]
    public void ClaudeHookEventsMapToStates()
    {
        var start = ClaudeHooks.ToSignal(Hook("UserPromptSubmit", extra: ("prompt", "幫我修好測試")))!;
        Assert.Equal("claude:s1", start.Key);
        Assert.Equal(JobState.Working, start.State);
        Assert.Equal("my-app", start.Title);
        Assert.Equal(@"C:\work\my-app", start.Group);
        Assert.Contains("幫我修好測試", start.Detail);

        var tool = ClaudeHooks.ToSignal(Hook("PostToolUse", extra: new[]
        {
            ("tool_name", (JsonNode?)"Bash"),
            ("tool_input", new JsonObject { ["command"] = "dotnet test", ["description"] = "Run tests" }),
        }))!;
        Assert.Equal(JobState.Working, tool.State);
        Assert.Equal("Bash：Run tests", tool.Text);

        var ask = ClaudeHooks.ToSignal(Hook("PermissionRequest", extra: new[]
        {
            ("tool_name", (JsonNode?)"Edit"),
            ("tool_input", new JsonObject { ["file_path"] = @"C:\work\my-app\Program.cs" }),
        }))!;
        Assert.Equal(JobState.NeedsYou, ask.State);
        Assert.Equal("要你核准：Edit：Program.cs", ask.Text);

        var note = ClaudeHooks.ToSignal(Hook("Notification", extra: new[]
            { ("message", (JsonNode?)"Claude needs your permission to use Bash"), ("notification_type", "permission_prompt") }))!;
        Assert.Equal(JobState.NeedsYou, note.State);
        Assert.Null(ClaudeHooks.ToSignal(Hook("Notification", extra: ("notification_type", "idle_prompt"))));
        Assert.Null(ClaudeHooks.ToSignal(Hook("Notification", extra: ("notification_type", "auth_success"))));

        var stop = ClaudeHooks.ToSignal(Hook("Stop", extra: ("last_assistant_message", "## 修好了\n\n三個測試都通過。")))!;
        Assert.Equal(JobState.Done, stop.State);
        Assert.Equal("修好了", stop.Text);
        Assert.Contains("三個測試都通過", stop.Detail);

        Assert.Equal(JobState.Failed, ClaudeHooks.ToSignal(Hook("StopFailure"))!.State);
        Assert.True(ClaudeHooks.ToSignal(Hook("SessionEnd", extra: ("reason", "prompt_input_exit")))!.Ended);
        Assert.Null(ClaudeHooks.ToSignal(Hook("SubagentStop")));
        Assert.Null(ClaudeHooks.ToSignal(new JsonObject { ["hook_event_name"] = "Stop" })); // 沒有 session_id

        // session 有自訂標題時用標題
        Assert.Equal("修 bug", ClaudeHooks.ToSignal(Hook("UserPromptSubmit", extra: ("session_title", "修 bug")))!.Title);
    }

    [Fact]
    public void InstallingHooksKeepsTheUsersOwnSettings()
    {
        var original = JsonNode.Parse("""
        {
          "model": "opus",
          "permissions": { "allow": ["Bash(npm test)"] },
          "hooks": {
            "Stop": [ { "hooks": [ { "type": "command", "command": "say done" } ] } ],
            "PreToolUse": [ { "matcher": "Bash", "hooks": [ { "type": "command", "command": "check.sh" } ] } ]
          }
        }
        """)!.AsObject();
        const string exe = @"C:\Program Files\DesktopPet\DesktopPet.exe";
        Assert.False(ClaudeHooks.IsInstalled(original, exe));

        var installed = ClaudeHooks.Install(original, exe);
        Assert.True(ClaudeHooks.IsInstalled(installed, exe));
        Assert.Equal("opus", installed["model"]!.GetValue<string>());
        // 使用者的 hook 還在
        Assert.Contains("say done", installed["hooks"]!["Stop"]!.ToJsonString());
        Assert.Contains("check.sh", installed["hooks"]!["PreToolUse"]!.ToJsonString());
        // 我們的 hook：直接執行 exe（不經過 shell）、在背景跑
        var ours = installed["hooks"]!["Stop"]!.AsArray().Last()!["hooks"]![0]!.AsObject();
        Assert.Equal(exe, ours["command"]!.GetValue<string>());
        Assert.Equal("[\"signal\",\"claude-code\"]", ours["args"]!.ToJsonString());
        Assert.True(ours["async"]!.GetValue<bool>());
        foreach (var ev in ClaudeHooks.Events) Assert.NotNull(installed["hooks"]![ev]);
        // 傳進去的不會被改
        Assert.False(ClaudeHooks.IsInstalled(original, exe));

        // 再裝一次（或程式搬了位置）不會重複
        var again = ClaudeHooks.Install(installed, @"D:\Apps\DesktopPet\DesktopPet.exe");
        Assert.Equal(2, again["hooks"]!["Stop"]!.AsArray().Count);
        Assert.False(ClaudeHooks.IsInstalled(again, exe));
        Assert.True(ClaudeHooks.IsInstalled(again, @"D:\Apps\DesktopPet\DesktopPet.exe"));

        // 拿掉：回到原本的樣子
        var removed = ClaudeHooks.Uninstall(again);
        Assert.Equal(original.ToJsonString(), removed.ToJsonString());

        // 原本沒有 hooks 的設定：裝了再拿掉，也回到原本的樣子
        var plain = new JsonObject { ["model"] = "sonnet" };
        Assert.Equal(plain.ToJsonString(), ClaudeHooks.Uninstall(ClaudeHooks.Install(plain, exe)).ToJsonString());
    }

    // ───────── 工作看板 ─────────

    private sealed class Clock
    {
        public DateTime Now = new(2026, 12, 5, 9, 0, 0);
        public void Add(double seconds) => Now = Now.AddSeconds(seconds);
    }

    private static (JobBoard Board, Clock Clock, List<Job> Wanted) Board()
    {
        var c = new Clock();
        var b = new JobBoard { Clock = () => c.Now };
        var wanted = new List<Job>();
        b.WorkerWanted += j => wanted.Add(j);
        return (b, c, wanted);
    }

    private static JobSignal Claude(string session, JobState? state, string group = "C:/a")
        => new("claude:" + session, JobKind.ClaudeCode, state) { Title = session, Group = group };

    [Fact]
    public void SessionsGoToFreePets()
    {
        var (b, c, wanted) = Board();
        b.AddWorker(1, acceptsAgents: true);
        b.AddWorker(2, acceptsAgents: true);
        b.AddWorker(3, acceptsAgents: false); // 負責別的事（例如指令）

        // 沒事的 session 不佔用寵物
        Assert.Null(b.Apply(Claude("idle", null)));
        Assert.Null(b.Apply(Claude("idle", JobState.Idle)));
        Assert.Empty(b.Jobs);

        var a = b.Apply(Claude("a", JobState.Working))!;
        var bb = b.Apply(Claude("b", JobState.Working, "C:/b"))!;
        Assert.Equal(1, a.Worker);
        Assert.Equal(2, bb.Worker);

        // 沒有空的寵物：要一隻臨時小幫手（只要一次）
        var cc = b.Apply(Claude("c", JobState.Working, "C:/c"))!;
        Assert.Null(cc.Worker);
        b.Apply(Claude("c", JobState.NeedsYou, "C:/c"));
        Assert.Single(wanted);
        b.AddWorker(10, acceptsAgents: true, temporary: true);
        Assert.Equal(10, cc.Worker);

        // a 結束：寵物 1 空出來
        b.Apply(Claude("a", null) with { Ended = true });
        c.Add(5);
        b.Tick();
        Assert.Null(b.Get("claude:a"));
        Assert.Null(b.JobOf(1));

        // 同一個專案的新 session 優先給上次負責的寵物（寵物 1 負責過 C:/a）
        b.Apply(Claude("b", JobState.Done, "C:/b"));
        var d = b.Apply(Claude("d", JobState.Working, "C:/a"))!;
        Assert.Equal(1, d.Worker);
    }

    [Fact]
    public void QuietSessionsLendTheirPetToNewWork()
    {
        var (b, c, wanted) = Board();
        b.AddWorker(1, acceptsAgents: true);
        var a = b.Apply(Claude("a", JobState.Done))!;
        Assert.Equal(1, a.Worker);

        // 還沒看過的「完成」不會被搶走
        c.Add(60 * 30);
        var n = b.Apply(Claude("new", JobState.Working, "C:/n"))!;
        Assert.Null(n.Worker);
        Assert.Single(wanted);

        // 看過、安靜很久：新的工作可以接手；a 又開始做事時重新找寵物
        b.Acknowledge("claude:a");
        b.Tick();
        Assert.Equal(1, n.Worker);
        Assert.Null(a.Worker);
        b.Apply(Claude("a", JobState.Working));
        Assert.Null(a.Worker);
        Assert.Equal(2, wanted.Count);
    }

    [Fact]
    public void AHelperAddedWhileAssigningIsOnlyCalledOncePerJob()
    {
        var (b, _, wanted) = Board();
        b.AddWorker(1, acceptsAgents: true);
        b.AddWorker(2, acceptsAgents: true);
        var x = b.Apply(Claude("x", JobState.Working, "C:/x"))!;
        var y = b.Apply(Claude("y", JobState.Working, "C:/y"))!;
        // 兩隻寵物都被交代了指令：兩個 session 同時在等寵物
        b.Apply(new JobSignal("cmd:1", JobKind.Command, JobState.Working), worker: 1);
        b.Apply(new JobSignal("cmd:2", JobKind.Command, JobState.Working), worker: 2);
        Assert.Null(x.Worker);
        Assert.Null(y.Worker);

        // 沒有空的寵物就馬上加一隻小幫手（在看板分配到一半的時候）：每份工作只叫一隻
        int next = 10;
        b.WorkerWanted += _ => b.AddWorker(next++, acceptsAgents: true, temporary: true);
        b.Tick();
        Assert.Equal(12, next);
        Assert.Equal(2, wanted.Count);
        Assert.Equal(new[] { 10, 11 }, new[] { x.Worker!.Value, y.Worker!.Value }.OrderBy(v => v));
    }

    [Fact]
    public void WebHeartbeatsDoNotHoldThePetForever()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, acceptsAgents: true);
        JobSignal Tab(string state) => SignalPayloads.Web(new JsonObject { ["conversation"] = "x", ["state"] = state })!;
        var web = b.Apply(Tab("working"))!;
        b.Apply(Tab("done"));
        b.Acknowledge(web.Key);
        // 分頁還開著（每 5 秒心跳一次、狀態待命）：10 分鐘後寵物可以接別的工作
        for (int i = 0; i < 12 * 11; i++)
        {
            c.Add(5);
            b.Apply(Tab("idle"));
        }
        var other = b.Apply(Claude("other", JobState.Working))!;
        Assert.Equal(1, other.Worker);
        Assert.Null(web.Worker);
        Assert.False(web.Ended);
    }

    [Fact]
    public void NewRequestsCallAgainEvenInTheSameState()
    {
        var (b, _, _) = Board();
        b.AddWorker(1, true);
        var j = b.Apply(Claude("a", JobState.NeedsYou))!;
        Assert.True(j.Pending);
        b.Acknowledge(j.Key);
        Assert.False(j.Pending);
        b.Apply(Claude("a", JobState.NeedsYou) with { Text = "要你核准：Bash" });
        Assert.True(j.Pending);
        b.Apply(Claude("a", JobState.Working));
        Assert.False(j.Pending);
        Assert.Equal(new[] { JobState.NeedsYou, JobState.NeedsYou, JobState.Working }, j.History.Select(h => h.State));
    }

    [Fact]
    public void RepeatedReportsDoNotCallAgainOnceSeen()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, true);

        // 同一個事件被送了兩次（例如全域和專案各設了一個一樣的 hook）：看過之後不再叫
        var done = Claude("a", JobState.Done) with { Text = "做完了", Detail = "回覆" };
        var j = b.Apply(done)!;
        b.Acknowledge(j.Key);
        c.Add(1);
        b.Apply(done);
        Assert.False(j.Pending);
        Assert.Single(j.History);
        // 隔一陣子又來一次一樣的完成：是新的一輪，要叫
        c.Add(30);
        b.Apply(done);
        Assert.True(j.Pending);
        // 內容不一樣：馬上就是新的消息
        b.Acknowledge(j.Key);
        b.Apply(done with { Text = "又做完了" });
        Assert.True(j.Pending);

        // claude.ai 的分頁每 5 秒回報一次目前的狀態（心跳）：在小卡看過之後，同一個「完成」不會一直重新叫
        JobSignal Tab(string state, string text = "回覆好了")
            => SignalPayloads.Web(new JsonObject { ["conversation"] = "x", ["state"] = state, ["text"] = text })!;
        b.Remove(j.Key);
        var web = b.Apply(Tab("working"))!;
        b.Apply(Tab("done"));
        Assert.True(web.Pending);
        b.Acknowledge(web.Key);
        for (int i = 0; i < 20; i++)
        {
            c.Add(5);
            b.Apply(Tab("done"));
        }
        Assert.False(web.Pending);
        // 下一則回覆：先變回回覆中，做完時再叫
        b.Apply(Tab("working", "回覆中…"));
        b.Apply(Tab("done", "第二則"));
        Assert.True(web.Pending);
    }

    private static JobSignal Reply(string state, string text = "", string detail = "")
        => SignalPayloads.Web(new JsonObject { ["conversation"] = "x", ["title"] = "網頁睡眠功能", ["state"] = state, ["text"] = text, ["detail"] = detail })!;

    [Fact]
    public void AWebReplyYouAlreadyReadDoesNotCallAgain()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, true);
        const string first = "比較擴充功能與自行寫腳本的做法。";
        var web = b.Apply(Reply("working", "回覆中…"))!;
        b.Apply(Reply("done", first, first + "\n\n第一種……"));
        Assert.True(web.Pending);

        // 在分頁裡看過了（完成 → 待命），之後頁面重畫、偵測閃一下又回報同一則「回覆好了」：不再叫
        b.Apply(Reply("idle", "", first + "\n\n第一種……"));
        b.Apply(Reply("working", first));
        b.Apply(Reply("done", first, first + "\n\n第一種……  "));
        Assert.False(web.Pending);

        // 在小卡看過了（分頁還在報「完成」），內容的結尾變了一點（頁面重畫）：也不再叫
        b.Apply(Reply("working", "回覆中…"));
        const string second = "第二則回覆";
        b.Apply(Reply("done", second, second + "\n內容"));
        Assert.True(web.Pending);
        b.Acknowledge(web.Key);
        c.Add(5);
        b.Apply(Reply("done", second, second + "\n內容\n複製"));
        Assert.False(web.Pending);

        // 真的有新的回覆：叫你
        b.Apply(Reply("working", "回覆中…"));
        b.Apply(Reply("done", "第三則", "第三則"));
        Assert.True(web.Pending);

        // 讀不到回覆的內容（頁面改版）：每一則看起來都一樣，不能因此都不叫
        b.Acknowledge(web.Key);
        b.Apply(Reply("working", "回覆中…"));
        b.Apply(Reply("done", "回覆好了"));
        b.Acknowledge(web.Key);
        b.Apply(Reply("working", "回覆中…"));
        b.Apply(Reply("done", "回覆好了"));
        Assert.True(web.Pending);
    }

    [Fact]
    public void PuttingDownAWebChatKeepsItInTheListUntilTheNextReply()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, true);
        var web = b.Apply(Reply("working", "回覆中…"))!;
        b.Apply(Reply("done", "第一則", "第一則"));
        Assert.Equal(1, web.Worker);

        // 先放下：寵物不負責、不叫，但工作還在（可以再打開小卡）
        b.Dismiss(web.Key);
        Assert.True(web.Dismissed);
        Assert.Null(web.Worker);
        Assert.False(web.Pending);
        Assert.Same(web, b.Get(web.Key));
        Assert.Null(b.JobOf(1));

        // 分頁的心跳（待命、同一則完成）：還留著、不叫、寵物不接
        for (int i = 0; i < 30; i++)
        {
            c.Add(5);
            b.Apply(Reply(i % 2 == 0 ? "idle" : "done", i % 2 == 0 ? "" : "第一則", "第一則"));
            b.Tick();
        }
        Assert.Same(web, b.Get(web.Key));
        Assert.Null(web.Worker);
        Assert.False(web.Pending);

        // 下一則回覆進行中：還是放著（不讓寵物跑去站在瀏覽器上）
        b.Apply(Reply("working", "回覆中…"));
        Assert.True(web.Dismissed);
        Assert.Null(web.Worker);

        // 回覆好了：回來、交給寵物叫你
        b.Apply(Reply("done", "第二則", "第二則"));
        Assert.False(web.Dismissed);
        Assert.True(web.Pending);
        Assert.Equal(1, web.Worker);

        // 從清單真的拿掉：分頁的心跳（待命）不會再把它建立回來
        b.Remove(web.Key);
        b.Apply(Reply("idle", "", "第二則"));
        Assert.Null(b.Get(web.Key));
    }

    [Fact]
    public void OpeningAnOldResultDoesNotMakeItDisappear()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, true);
        var j = b.Apply(new JobSignal("watch:el-1", JobKind.Watch, JobState.Done) { Title = "聊天", Text = "新訊息" })!;
        // 通知放了很久才點開小卡：不會在下一秒就被收掉（小卡跟著關掉）
        c.Add(b.SignalKeep.TotalSeconds + 60);
        b.Tick();
        Assert.NotNull(b.Get(j.Key));
        b.Acknowledge(j.Key);
        c.Add(1);
        b.Tick();
        Assert.NotNull(b.Get(j.Key));
        // 看過之後一陣子才收掉
        c.Add(b.SignalKeep.TotalSeconds + 1);
        b.Tick();
        Assert.Null(b.Get(j.Key));
    }

    [Fact]
    public void ExplicitJobsStayWithTheirPetAndWebTabsTimeOut()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, acceptsAgents: false);
        b.AddWorker(2, acceptsAgents: true);
        var cmd = b.Apply(new JobSignal("cmd:1", JobKind.Command, JobState.Idle) { Title = "測試" }, worker: 1)!;
        Assert.Equal(1, cmd.Worker); // 指定的工作就算是待命也會建立

        var web = b.Apply(SignalPayloads.Web(new JsonObject { ["conversation"] = "abc", ["title"] = "旅行計畫", ["state"] = "working" })!)!;
        Assert.Equal(2, web.Worker);
        Assert.Equal("旅行計畫", web.Title);
        c.Add(120); // 分頁沒有再回報
        b.Tick();
        Assert.True(web.Ended);
        c.Add(5);
        b.Tick();
        Assert.Null(b.Get(web.Key));
        Assert.NotNull(b.Get("cmd:1"));

        // 寵物離開：負責的工作改成沒人負責
        b.RemoveWorker(1);
        Assert.Null(cmd.Worker);
    }

    [Fact]
    public void GenericSignalsParseStatesAndAliases()
    {
        var s = SignalPayloads.Generic(new JsonObject { ["job"] = "build", ["state"] = "running", ["progress"] = 0.4, ["text"] = "編譯中" })!;
        Assert.Equal("signal:build", s.Key);
        Assert.Equal(JobState.Working, s.State);
        Assert.Equal(0.4, s.Progress);
        Assert.Equal("build", s.Title);
        Assert.Equal(JobState.Done, SignalPayloads.ParseState("success"));
        Assert.Equal(JobState.Failed, SignalPayloads.ParseState("ERROR"));
        Assert.Equal(JobState.NeedsYou, SignalPayloads.ParseState("needs-you"));
        Assert.Null(SignalPayloads.ParseState("whatever"));
        Assert.Null(SignalPayloads.Generic(new JsonObject { ["state"] = "done" }));
        Assert.Null(SignalPayloads.Web(new JsonObject { ["state"] = "done" }));
    }

    // ───────── 本機伺服器 ─────────

    [Fact]
    public async Task SignalServerAcceptsLocalProgramsAndExtensionsOnly()
    {
        var got = new List<SignalRequest>();
        using var server = new SignalServer(0, r =>
        {
            lock (got) got.Add(r);
            return r.Path == "/v1/signal" ? SignalResponse.Ok() : SignalResponse.Error(404, "沒有這個");
        });
        server.Start();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        async Task<HttpStatusCode> Post(string path, string body, string? origin = null, string? host = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (origin != null) req.Headers.Add("Origin", origin);
            if (host != null) req.Headers.Host = host;
            using var resp = await http.SendAsync(req);
            return resp.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await Post("/v1/signal", "{\"job\":\"build\",\"state\":\"done\"}"));
        Assert.Equal(HttpStatusCode.OK, await Post("/v1/signal", "{}", origin: "chrome-extension://abcdef"));
        Assert.Equal(HttpStatusCode.NotFound, await Post("/v1/nothing", "{}"));
        // 一般網頁不能假冒回報；別的 Host（DNS rebinding）也不行
        Assert.Equal(HttpStatusCode.Forbidden, await Post("/v1/signal", "{}", origin: "https://evil.example"));
        Assert.Equal(HttpStatusCode.Forbidden, await Post("/v1/signal", "{}", origin: "null"));
        Assert.Equal(HttpStatusCode.Forbidden, await Post("/v1/signal", "{}", host: $"evil.example:{server.Port}"));

        lock (got)
        {
            Assert.Equal(3, got.Count);
            Assert.Contains("\"build\"", got[0].Body);
            Assert.Equal("chrome-extension://abcdef", got[1].Origin);
        }
    }

    [Fact]
    public void RouterTurnsRequestsIntoSignals()
    {
        var got = new List<JobSignal>();
        var now = new DateTime(2026, 12, 5, 9, 0, 0);
        var router = new JobRouter(got.Add) { Clock = () => now };
        SignalResponse Req(string method, string path, string body = "", string? origin = null)
            => router.Handle(new SignalRequest(method, path, "", origin, body));

        Assert.Contains("DesktopPet", Req("GET", "/v1/ping").Json);

        // signal claude-code 轉送：只留整理過的欄位
        var hook = ClaudeHooks.ToSignal(Hook("PermissionRequest", extra: new[]
        {
            ("tool_name", (JsonNode?)"Bash"),
            ("tool_input", new JsonObject { ["command"] = "rm -rf build" }),
        }), window: 0x1234)!;
        var relay = SignalPayloads.ToRelay(hook);
        Assert.Null(relay["tool_input"]);
        Assert.Equal(200, Req("POST", "/v1/relay", relay.ToJsonString()).Status);
        Assert.Equal(hook, got[^1]);
        // 瀏覽器不能用轉送（只有本機程式）；也不能用轉送建立指令、計時的工作
        Assert.Equal(403, Req("POST", "/v1/relay", relay.ToJsonString(), origin: "chrome-extension://x").Status);
        Assert.Equal(400, Req("POST", "/v1/relay", "{\"key\":\"cmd:1\",\"kind\":\"command\",\"state\":\"done\"}").Status);
        Assert.Equal(400, Req("POST", "/v1/relay", "{\"key\":\"signal:x\",\"kind\":\"claude-code\"}").Status);

        Assert.Equal(200, Req("POST", "/v1/signal", "{\"job\":\"build\",\"state\":\"failed\",\"text\":\"3 個錯誤\"}").Status);
        Assert.Equal(JobState.Failed, got[^1].State);
        Assert.Equal(400, Req("POST", "/v1/signal", "not json").Status);
        Assert.Equal(400, Req("POST", "/v1/signal", "{\"state\":\"done\"}").Status);
        Assert.Equal(404, Req("POST", "/v1/run", "{\"command\":\"calc\"}").Status);
        Assert.Equal(405, Req("DELETE", "/v1/signal").Status);

        // 「切到這個分頁」：下一次回報或來拿指令時交給擴充功能，只交一次
        const string web = "{\"conversation\":\"abc\",\"state\":\"working\"}";
        Assert.DoesNotContain("focus", Req("POST", "/v1/web", web, "chrome-extension://x").Json);
        router.RequestWebFocus("web:abc");
        Assert.Contains("\"focus\":true", Req("POST", "/v1/web", web, "chrome-extension://x").Json);
        Assert.DoesNotContain("focus", Req("POST", "/v1/web", web, "chrome-extension://x").Json);
        router.RequestWebFocus("web:abc");
        Assert.Contains("[\"web:abc\"]", Req("GET", "/v1/web/commands", origin: "chrome-extension://x").Json);
        Assert.Contains("[]", Req("GET", "/v1/web/commands", origin: "chrome-extension://x").Json);
        // 太久沒人拿就作廢
        router.RequestWebFocus("web:abc");
        now = now.AddMinutes(1);
        Assert.Contains("[]", Req("GET", "/v1/web/commands").Json);
        Assert.Equal(JobKind.Web, got[^1].Kind);

        // 「暫停這個盯哨」：擴充功能拿走之前，這個盯哨的回報不算（不再叫你），回覆裡請它暫停；只交一次、不會過期
        const string watch = "{\"watch\":\"el-3\",\"state\":\"done\",\"text\":\"1,280 → 1,180\"}";
        router.PauseWatch("web:abc"); // 不是盯哨的不收
        router.PauseWatch("watch:el-3");
        now = now.AddHours(3);
        int before = got.Count;
        var paused = Req("POST", "/v1/watch", watch, "chrome-extension://x").Json;
        Assert.Contains("\"pause\":true", paused);
        Assert.Equal(before, got.Count);
        Assert.DoesNotContain("pause", Req("POST", "/v1/watch", watch, "chrome-extension://x").Json);
        Assert.Equal(before + 1, got.Count);
        Assert.Equal(JobKind.Watch, got[^1].Kind);
        // 也可以從來拿指令的時候拿到
        router.PauseWatch("watch:el-3");
        Assert.Contains("\"pause\":[\"watch:el-3\"]", Req("GET", "/v1/web/commands", origin: "chrome-extension://x").Json);
        Assert.Contains("\"pause\":[]", Req("GET", "/v1/web/commands", origin: "chrome-extension://x").Json);
    }

    // ───────── 指令 ─────────

    [Fact]
    public async Task CommandRunnerCollectsOutputAndExitCode()
    {
        if (OperatingSystem.IsWindows()) return; // 指令語法是 sh 的
        var r = await CommandRunner.RunAsync("echo hello; echo oops 1>&2; exit 3", null);
        Assert.Equal(3, r.ExitCode);
        Assert.False(r.Succeeded);
        Assert.Contains("hello", r.Tail);
        Assert.Contains("oops", r.Tail);
        Assert.Equal("失敗（代碼 3）：oops", CommandRunner.Summary(r));

        var ok1 = await CommandRunner.RunAsync("echo a", null);
        var ok2 = await CommandRunner.RunAsync("echo a", null);
        var ok3 = await CommandRunner.RunAsync("echo b", null);
        Assert.True(ok1.Succeeded);
        Assert.Equal(ok1.OutputHash, ok2.OutputHash);
        Assert.NotEqual(ok1.OutputHash, ok3.OutputHash);

        var slow = await CommandRunner.RunAsync("sleep 5", null, new CommandOptions { Timeout = TimeSpan.FromMilliseconds(300) });
        Assert.True(slow.TimedOut);
        Assert.True(slow.Duration < TimeSpan.FromSeconds(4));

        var missing = await CommandRunner.RunAsync("echo x", "/no/such/folder/here");
        Assert.NotNull(missing.StartError);
    }

    // ───────── 計時 ─────────

    [Fact]
    public void CountdownAndPomodoro()
    {
        var t0 = new DateTime(2026, 12, 5, 9, 0, 0);
        var cd = Countdown.Simple(TimeSpan.FromMinutes(10), "泡茶");
        cd.Start(t0);
        var mid = cd.Signal("timer:1", t0.AddMinutes(5));
        Assert.Equal(JobState.Working, mid.State);
        Assert.Equal(0.5, mid.Progress!.Value, 3);
        Assert.Contains("5:00", mid.Text);
        var up = cd.Signal("timer:1", t0.AddMinutes(10));
        Assert.Equal(JobState.NeedsYou, up.State);
        Assert.Equal("時間到：泡茶", up.Text);
        cd.Next(t0.AddMinutes(11));
        Assert.True(cd.Over);
        Assert.Equal(JobState.Idle, cd.Signal("timer:1", t0.AddMinutes(12)).State);

        var pomo = Countdown.Pomodoro(25, 5, 15, 2);
        Assert.Equal(new[] { "專心", "休息", "專心", "長休息" }, pomo.Phases.Select(p => p.Label));
        pomo.Start(t0);
        Assert.Equal("休息一下吧", pomo.Signal("p", t0.AddMinutes(25)).Text);
        // 時間到了也不會自己開始下一段：要按「知道了」
        Assert.Equal(JobState.NeedsYou, pomo.Signal("p", t0.AddMinutes(40)).State);
        pomo.Next(t0.AddMinutes(40));
        Assert.Equal("休息", pomo.Phase.Label);
        Assert.Contains("休息　剩 5:00", pomo.Signal("p", t0.AddMinutes(40)).Text);
        for (int i = 0; i < 3; i++) pomo.Next(t0.AddMinutes(50));
        Assert.Equal("專心", pomo.Phase.Label);
        Assert.Equal(1, pomo.Cycle);
        Assert.False(pomo.Over);
    }

    // ───────── 其他程式的回報：結束工作 ─────────

    [Fact]
    public void EndedSignalFromAnyProgramFreesThePet()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, acceptsAgents: true);
        var router = new JobRouter(s => b.Apply(s));
        SignalResponse Post(string body) => router.Handle(new SignalRequest("POST", "/v1/signal", "", null, body));

        Assert.Equal(200, Post("{\"job\":\"a\",\"state\":\"working\",\"text\":\"開始做\"}").Status);
        Assert.Equal(1, b.Get("signal:a")!.Worker);
        Assert.Equal(200, Post("{\"job\":\"a\",\"state\":\"needs-you\"}").Status);
        Assert.True(b.Get("signal:a")!.Pending);

        // DesktopPet.exe signal --job a --ended
        Assert.Equal(200, Post("{\"job\":\"a\",\"ended\":true}").Status);
        var a = b.Get("signal:a")!;
        Assert.True(a.Ended);
        Assert.False(a.Pending);
        c.Add(4);
        b.Tick();
        Assert.Null(b.Get("signal:a"));
        Assert.Null(b.JobOf(1));

        // 結束一份不存在的工作：什麼都不做
        Assert.Equal(200, Post("{\"job\":\"nope\",\"ended\":true}").Status);
        Assert.Null(b.Get("signal:nope"));
    }

    // ───────── 指令的輸出 ─────────

    [Fact]
    public void OutputLinesFallBackPerLineForNonUtf8Output()
    {
        var big5 = OutputLines.CodePage(950)!;
        var lines = new List<string>();
        var o = new OutputLines(lines.Add, big5);
        var utf8 = Encoding.UTF8.GetBytes("建置成功\r\n");
        // cmd 自己的錯誤訊息還是用 Big5（chcp 65001 之後也一樣）
        var legacy = big5.GetBytes("'x' 不是內部或外部命令、可執行的程式或批次檔。\r\n");
        var all = utf8.Concat(legacy).Concat(Encoding.UTF8.GetBytes("進度 10%\r進度 20%\rdone")).ToArray();
        // 一個位元組一個位元組送進去：\r\n、多位元組的字被切開都要正確
        foreach (var b in all) o.Write(new[] { b });
        o.Flush();
        Assert.Equal(new[] { "建置成功", "'x' 不是內部或外部命令、可執行的程式或批次檔。", "進度 10%", "進度 20%", "done" }, lines);

        // UTF-8 的 BOM 拿掉；空行保留
        lines.Clear();
        var o2 = new OutputLines(lines.Add, big5);
        o2.Write(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i', (byte)'\n', (byte)'\n' });
        o2.Flush();
        Assert.Equal(new[] { "hi", "" }, lines);
    }

    [Fact]
    public async Task CommandsGetExtraEnvironment()
    {
        if (OperatingSystem.IsWindows()) return;
        var env = new Dictionary<string, string?> { ["DESKTOPPET"] = "/opt/pet/DesktopPet", ["PATH"] = CommandRunner.PathWith("/opt/pet") };
        var r = await CommandRunner.RunAsync("echo \"$DESKTOPPET\"; echo \"$PATH\"", null, new CommandOptions { Environment = env });
        Assert.True(r.Succeeded);
        Assert.Contains("/opt/pet/DesktopPet", r.Tail);
        Assert.EndsWith(":/opt/pet", r.LastLine);
    }

    [Fact]
    public void PickedScriptsBecomeCommands()
    {
        Assert.Equal("\"C:\\tools\\備份.bat\"", CommandRunner.ForFile(@"C:\tools\備份.bat"));
        Assert.Equal("\"C:\\tools\\app.exe\"", CommandRunner.ForFile("\"C:\\tools\\app.exe\""));
        Assert.Equal("powershell -NoProfile -ExecutionPolicy Bypass -File \"C:\\s\\x.ps1\"", CommandRunner.ForFile(@"C:\s\x.ps1"));
        Assert.Equal("python \"C:\\s\\x.py\"", CommandRunner.ForFile(@"C:\s\x.py"));
        Assert.Equal("node \"C:\\s\\x.js\"", CommandRunner.ForFile(@"C:\s\x.js"));
        Assert.Null(CommandRunner.ForFile(@"C:\s\notes.txt"));
        Assert.Null(CommandRunner.ForFile(""));
    }

    [Fact]
    public void PathGetsTheAppFolderOnce()
    {
        var sep = Path.PathSeparator;
        var path = $"/usr/bin{sep}/bin";
        var once = CommandRunner.PathWith("/opt/pet", path);
        Assert.Equal($"/usr/bin{sep}/bin{sep}/opt/pet", once);
        Assert.Equal(once, CommandRunner.PathWith("/opt/pet/", once));
        Assert.Equal("/opt/pet", CommandRunner.PathWith("/opt/pet", ""));
    }

    // ───────── 腳本跟寵物說話（::pet） ─────────

    [Theory]
    [InlineData("::pet progress 40 正在壓縮", null, 0.4, "正在壓縮", null)]
    [InlineData("  ::pet progress 75%", null, 0.75, null, null)]
    [InlineData("::pet progress 0.5", null, 0.5, null, null)]
    [InlineData("::PET needs-you 請插入隨身碟", JobState.NeedsYou, null, "請插入隨身碟", null)]
    [InlineData("::pet done 有 3 個新檔案", JobState.Done, null, "有 3 個新檔案", null)]
    [InlineData("::pet failed", JobState.Failed, null, null, null)]
    [InlineData("::pet working 繼續", JobState.Working, null, "繼續", null)]
    [InlineData("::pet idle 監控中", JobState.Idle, null, "監控中", null)]
    [InlineData("::pet text 下載第 3 個檔案", null, null, "下載第 3 個檔案", null)]
    [InlineData("::pet title 每日備份", null, null, null, "每日備份")]
    public void PetMarkersAreParsed(string line, JobState? state, double? progress, string? text, string? title)
    {
        var m = PetMarkers.Parse(line)!;
        Assert.NotNull(m);
        Assert.Equal(state, m.State);
        Assert.Equal(progress, m.Progress);
        Assert.Equal(text, m.Text);
        Assert.Equal(title, m.Title);
    }

    [Theory]
    [InlineData("echo ::pet done")]          // 不是行首
    [InlineData("::petdone")]
    [InlineData("::pet")]
    [InlineData("::pet progress abc")]
    [InlineData("::pet dance 跳舞")]
    [InlineData("一般的輸出")]
    public void OtherLinesAreNotMarkers(string line) => Assert.Null(PetMarkers.Parse(line));

    [Fact]
    public async Task MarkersGoToThePetAndStayOutOfTheOutput()
    {
        if (OperatingSystem.IsWindows()) return;
        var markers = new List<PetMarker>();
        var lines = new List<string>();
        var r = await CommandRunner.RunAsync("echo 開始; echo '::pet progress 50 一半'; echo '::pet needs-you 請看一下'; echo 結束",
            null, new CommandOptions { OnMarker = markers.Add, OnLine = lines.Add });
        Assert.True(r.Succeeded);
        Assert.Equal(2, markers.Count);
        Assert.Equal(0.5, markers[0].Progress);
        Assert.Equal(JobState.NeedsYou, markers[1].State);
        Assert.Equal(new[] { "開始", "結束" }, lines);
        Assert.DoesNotContain("::pet", r.Tail);
        // 進度不影響「輸出變了才叫我」
        var plain = await CommandRunner.RunAsync("echo 開始; echo 結束", null);
        Assert.Equal(plain.OutputHash, r.OutputHash);
    }

    [Fact]
    public async Task StoppingUsesTheGivenPolicyAndNoLimitMeansNoTimeout()
    {
        if (OperatingSystem.IsWindows()) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var r = await CommandRunner.RunAsync("sleep 5", null, new CommandOptions
        {
            Timeout = null,
            Stop = p => { p.Kill(entireProcessTree: true); return "有視窗的程式沒有關：EXCEL"; },
        }, cts.Token);
        Assert.True(r.Cancelled);
        Assert.False(r.TimedOut);
        Assert.Equal("已停止（有視窗的程式沒有關：EXCEL）", CommandRunner.Summary(r));

        var t = await CommandRunner.RunAsync("sleep 5", null, new CommandOptions
        {
            Timeout = TimeSpan.FromMilliseconds(200),
            Stop = p => { p.Kill(entireProcessTree: true); return "留下 1 個有視窗的程式"; },
        });
        Assert.StartsWith("超過時間，已停止（", CommandRunner.Summary(t));
        Assert.EndsWith("；留下 1 個有視窗的程式）", CommandRunner.Summary(t));
    }

    // ───────── 跑之前的檢查 ─────────

    private static byte[] FakeExe(ushort subsystem)
    {
        var b = new byte[512];
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
        b[0x80] = (byte)'P'; b[0x81] = (byte)'E';
        BitConverter.GetBytes(subsystem).CopyTo(b, 0x80 + 24 + 68);
        return b;
    }

    [Fact]
    public void ExecutableKindComesFromThePeHeader()
    {
        Assert.Equal(Executables.Kind.Gui, Executables.KindOf(FakeExe(2)));
        Assert.Equal(Executables.Kind.Console, Executables.KindOf(FakeExe(3)));
        Assert.Equal(Executables.Kind.Unknown, Executables.KindOf(Encoding.ASCII.GetBytes("#!/bin/sh\necho hi\n")));
        Assert.Equal(Executables.Kind.Unknown, Executables.KindOf(FakeExe(3).AsSpan(0, 100)));
    }

    [Theory]
    [InlineData("python \"x.py\"", "python")]
    [InlineData("\"C:\\Program Files\\Office\\EXCEL.EXE\" /x", "C:\\Program Files\\Office\\EXCEL.EXE")]
    [InlineData("  git pull&&echo ok", "git")]
    [InlineData("dir>list.txt", "dir")]
    public void FirstWordIsTheProgram(string command, string first) => Assert.Equal(first, Executables.FirstWord(command));

    [Fact]
    public void HintsForMissingAndWindowedPrograms()
    {
        var dir = Directory.CreateTempSubdirectory("petexe").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "excel.exe"), FakeExe(2));
            File.WriteAllBytes(Path.Combine(dir, "tool.exe"), FakeExe(3));
            var bin = Path.Combine(dir, "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllBytes(Path.Combine(bin, "node.exe"), FakeExe(3));
            var path = bin;
            const string ext = ".com;.exe;.bat;.cmd"; // Windows 的檔名不分大小寫；這裡在 Linux 跑，用小寫

            Assert.Equal(Path.Combine(bin, "node.exe"), Executables.Find("node", path, ext));
            Assert.Null(Executables.Find("python", path, ext));
            Assert.Contains("找不到「python」", Executables.Hint("python \"x.py\"", path, ext, dir));
            Assert.Null(Executables.Hint("node x.js", path, ext, dir));
            // 目前的資料夾裡的程式也找得到；有視窗的程式要提醒
            Assert.Null(Executables.Hint("tool --all", path, ext, dir));
            Assert.Contains("有視窗的程式", Executables.Hint("\"" + Path.Combine(dir, "excel.exe") + "\"", path, ext, dir));
            Assert.Contains("有視窗的程式", Executables.Hint("excel", path, ext, dir));
            // cmd 內建的、環境變數不檢查
            Assert.Null(Executables.Hint("echo hi", path, ext, dir));
            Assert.Null(Executables.Hint("%DESKTOPPET% signal --job a", path, ext, dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ───────── 瀏覽器盯哨（擴充功能） ─────────

    [Fact]
    public void BrowserWatchesGoToFreePetsAndClearAfterSeen()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, acceptsAgents: true);
        var router = new JobRouter(s => b.Apply(s));
        SignalResponse Post(string body, string? origin = "chrome-extension://abc")
            => router.Handle(new SignalRequest("POST", "/v1/watch", "", origin, body));

        // 盯著的東西變了
        Assert.Equal(200, Post("{\"watch\":\"el-1\",\"title\":\"顯示卡價格\",\"state\":\"done\",\"text\":\"18,990 → 17,990\"}").Status);
        var j = b.Get("watch:el-1")!;
        Assert.Equal(JobKind.Watch, j.Kind);
        Assert.Equal(1, j.Worker);
        Assert.True(j.Pending);
        Assert.Equal("顯示卡價格", j.Title);
        Assert.Equal(400, Post("{\"state\":\"done\"}").Status);

        // 看過之後一陣子收掉，寵物空出來
        b.Acknowledge("watch:el-1");
        c.Add(b.SignalKeep.TotalSeconds + 1);
        b.Tick();
        Assert.Null(b.Get("watch:el-1"));
        Assert.Null(b.JobOf(1));

        // 下載中 → 取消
        Assert.Equal(200, Post("{\"watch\":\"dl-7\",\"title\":\"a.zip\",\"state\":\"working\",\"progress\":0.4}").Status);
        Assert.Equal(0.4, b.Get("watch:dl-7")!.Progress);
        Assert.Equal(200, Post("{\"watch\":\"dl-7\",\"ended\":true}").Status);
        Assert.True(b.Get("watch:dl-7")!.Ended);
    }

    [Fact]
    public void WatchesCanAskForAPetAndStayWithIt()
    {
        var (b, c, _) = Board();
        b.AddWorker(1, acceptsAgents: true);
        b.AddWorker(2, acceptsAgents: false); // 粉紅：不自動接工作，只負責指定給牠的
        b.AddWorker(3, acceptsAgents: true);
        var kinds = new Dictionary<int, string> { [1] = "bobo", [2] = "mochi", [3] = "spark" };
        b.PetOf = k => kinds.GetValueOrDefault(k);
        var router = new JobRouter(s => b.Apply(s));
        void Post(string body) => Assert.Equal(200, router.Handle(new SignalRequest("POST", "/v1/watch", "", "chrome-extension://abc", body)).Status);

        // 指定給麻糬：就算牠沒勾「自動接」也交給牠
        Post("{\"watch\":\"el-amy\",\"title\":\"Amy\",\"state\":\"done\",\"text\":\"你還有多少token?\",\"pet\":\"MOCHI\"}");
        var amy = b.Get("watch:el-amy")!;
        Assert.Equal(2, amy.Worker);
        Assert.Equal("MOCHI", amy.Pet);

        // 沒指定的不會交給不自動接的麻糬
        Post("{\"watch\":\"el-bob\",\"title\":\"Bob\",\"state\":\"done\",\"text\":\"開會囉\"}");
        Assert.NotEqual(2, b.Get("watch:el-bob")!.Worker);

        // 麻糬在忙（Amy 還沒看）：另一個指定給麻糬的盯哨先交給別隻
        Post("{\"watch\":\"el-cat\",\"title\":\"Cat\",\"state\":\"done\",\"text\":\"嗨\",\"pet\":\"mochi\"}");
        Assert.NotNull(b.Get("watch:el-cat")!.Worker);
        Assert.NotEqual(2, b.Get("watch:el-cat")!.Worker);

        // 同一個盯哨收掉之後再來：交給上次負責的寵物（每個聊天對象有固定的寵物）
        int bobPet = b.Get("watch:el-bob")!.Worker!.Value;
        b.Acknowledge("watch:el-bob");
        c.Add(b.SignalKeep.TotalSeconds + 1);
        b.Tick();
        Assert.Null(b.Get("watch:el-bob"));
        Post("{\"watch\":\"el-bob\",\"title\":\"Bob\",\"state\":\"done\",\"text\":\"人呢？\"}");
        Assert.Equal(bobPet, b.Get("watch:el-bob")!.Worker);

        // 空字串 = 不再指定
        Post("{\"watch\":\"el-amy\",\"pet\":\"\"}");
        Assert.Null(b.Get("watch:el-amy")!.Pet);
    }

    [Fact]
    public void BrowserJobsCarryTheirWindowPlace()
    {
        var (b, _, _) = Board();
        b.AddWorker(1, acceptsAgents: true);
        var router = new JobRouter(s => b.Apply(s));
        void Post(string path, string body) => Assert.Equal(200, router.Handle(new SignalRequest("POST", path, "", "chrome-extension://abc", body)).Status);

        Post("/v1/web", "{\"conversation\":\"c1\",\"tab\":3,\"state\":\"working\",\"place\":{\"left\":-8,\"top\":-8,\"width\":1296,\"height\":736,\"title\":\"Claude\"}}");
        var web = b.Get("web:c1")!;
        Assert.Equal(new WindowHint(-8, -8, 1296, 736, "Claude"), web.Place);
        Assert.True(web.AtWork);
        // 沒附上位置的回報：沿用上一次的
        Post("/v1/web", "{\"conversation\":\"c1\",\"tab\":3,\"state\":\"needs-you\"}");
        Assert.NotNull(b.Get("web:c1")!.Place);

        Post("/v1/watch", "{\"watch\":\"el-1\",\"state\":\"done\",\"text\":\"新訊息\",\"place\":{\"left\":100,\"top\":50,\"width\":900,\"height\":700}}");
        Assert.Equal(new WindowHint(100, 50, 900, 700, null), b.Get("watch:el-1")!.Place);

        // 不合理的位置不算
        Assert.Null(SignalPayloads.PlaceOf(JsonNode.Parse("{\"left\":0,\"top\":0,\"width\":10,\"height\":800}")));
        Assert.Null(SignalPayloads.PlaceOf(JsonNode.Parse("{\"left\":\"x\",\"top\":0,\"width\":800,\"height\":800}")));
        Assert.Null(SignalPayloads.PlaceOf(JsonNode.Parse("[1,2]")));
    }

    [Fact]
    public void PetsStayAtWorkUntilTheResultIsSeen()
    {
        Assert.True(Job.IsAtWork(JobState.Working, true));
        Assert.True(Job.IsAtWork(JobState.NeedsYou, true)); // 看過了，但還在等你回覆
        Assert.True(Job.IsAtWork(JobState.Done, false));
        Assert.False(Job.IsAtWork(JobState.Done, true));
        Assert.False(Job.IsAtWork(JobState.Failed, true));
        Assert.False(Job.IsAtWork(JobState.Idle, false));
        Assert.False(Job.IsAtWork(null, false));
    }

    [Fact]
    public void QuietWatchesOnlyShowTheBubble()
    {
        var (b, _, _) = Board();
        b.AddWorker(1, acceptsAgents: true);
        var router = new JobRouter(s => b.Apply(s));
        router.Handle(new SignalRequest("POST", "/v1/watch", "", "chrome-extension://abc",
            "{\"watch\":\"el-1\",\"title\":\"群組\",\"state\":\"done\",\"text\":\"午餐吃什麼\",\"quiet\":true}"));
        var j = b.Get("watch:el-1")!;
        Assert.True(j.Quiet);
        Assert.True(j.Pending); // 對話框照樣顯示，等你看
        router.Handle(new SignalRequest("POST", "/v1/watch", "", "chrome-extension://abc", "{\"watch\":\"el-1\",\"quiet\":false}"));
        Assert.False(j.Quiet);
        router.Handle(new SignalRequest("POST", "/v1/watch", "", "chrome-extension://abc", "{\"watch\":\"el-1\",\"text\":\"x\"}"));
        Assert.False(j.Quiet); // 沒寫 = 不變
    }

    [Fact]
    public void ThePetListIsAvailableToTheExtension()
    {
        var router = new JobRouter(_ => { });
        router.SetPets(new[] { new PetChoice("mochi", "麻糬"), new PetChoice("spark", "霹霹"), new PetChoice("mochi", "麻糬") });
        var r = router.Handle(new SignalRequest("GET", "/v1/pets", "", "chrome-extension://abc", ""));
        Assert.Equal(200, r.Status);
        var o = System.Text.Json.Nodes.JsonNode.Parse(r.Json)!;
        var pets = o["pets"]!.AsArray();
        Assert.Equal(2, pets.Count);
        Assert.Equal("mochi", (string?)pets[0]!["id"]);
        Assert.Equal("麻糬", (string?)pets[0]!["name"]);
    }
}

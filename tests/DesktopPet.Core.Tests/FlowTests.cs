using DesktopPet.Core.Features.Flows;
using DesktopPet.Core.Features.Jobs;
using Xunit;

namespace DesktopPet.Core.Tests;

/// <summary>流程：觸發 → 照順序呼叫你的程式 → 回報結果。寵物只負責觸發與串接。</summary>
public class FlowTests
{
    private static FlowDefinition Flow(params string[] commands) => new()
    {
        Name = "測試",
        Steps = commands.Select((c, i) => new FlowStep { Name = "第" + (i + 1) + "步", Command = c }).ToList(),
    };

    /// <summary>假的執行：記下每個指令；指令裡有 FAIL 就失敗，::pet 開頭的部分當作腳本印出來的行。</summary>
    private sealed class Fake
    {
        public readonly List<(string Command, string? Folder, IReadOnlyDictionary<string, string?> Env)> Calls = new();

        public Task<CommandResult> Run(string command, string? folder, CommandOptions o, CancellationToken ct)
        {
            Calls.Add((command, folder, o.Environment!));
            foreach (var part in command.Split(" && "))
                if (PetMarkers.Parse(part) is { } m) o.OnMarker?.Invoke(m);
            return Task.FromResult(new CommandResult { ExitCode = command.Contains("FAIL") ? 1 : 0, LastLine = command });
        }
    }

    private static Dictionary<string, string> Vars(FlowDefinition f, FlowState? s = null, string reason = "manual")
        => FlowVars.Start(f, s ?? new FlowState(), reason, new DateTime(2026, 12, 5, 9, 30, 0));

    // ───────── ::pet set／skip ─────────

    [Fact]
    public void ScriptsCanPassValuesAndSkip()
    {
        var m = PetMarkers.Parse(@"::pet set dest=D:\歸檔\A001 2026");
        Assert.Equal(new KeyValuePair<string, string>("dest", @"D:\歸檔\A001 2026"), m!.Set);
        Assert.Equal("Quoted", PetMarkers.Parse("::pet set Name=\"Quoted\"")!.Set!.Value.Value);
        Assert.Equal("name", PetMarkers.Parse("::pet set Name=x")!.Set!.Value.Key); // 名稱不分大小寫
        Assert.Equal("", PetMarkers.Parse("::pet set empty=")!.Set!.Value.Value);
        var longPath = new string('a', 300);
        Assert.Equal(longPath, PetMarkers.Parse("::pet set p=" + longPath)!.Set!.Value.Value); // 路徑不截短
        Assert.Null(PetMarkers.Parse("::pet set 1abc=x"));
        Assert.Null(PetMarkers.Parse("::pet set a-b=x"));
        Assert.Null(PetMarkers.Parse("::pet set =x"));
        Assert.Null(PetMarkers.Parse("::pet set novalue"));
        Assert.Equal("還沒有完成.txt", PetMarkers.Parse("::pet skip 還沒有完成.txt")!.Skip);
        Assert.Equal("", PetMarkers.Parse("::pet skip")!.Skip);
    }

    // ───────── 參數 ─────────

    [Fact]
    public void PlaceholdersAreExpandedAndOthersLeftAlone()
    {
        var f = Flow("x");
        f.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Folder, Folder = @"\\share\出貨\A001" };
        var s = new FlowState { Runs = 2, LastOk = new DateTime(2026, 12, 4, 17, 0, 5) };
        var v = Vars(f, s, "folder");
        Assert.Equal("3", v["run"]);
        Assert.Equal("2026-12-04 17:00:05", v["last_ok"]);
        Assert.Equal(@"\\share\出貨\A001", v["folder"]);
        Assert.Equal("2026-12-05", v["date"]);
        Assert.Equal("move.exe \"\\\\share\\出貨\\A001\" --run 3 --why folder",
            FlowVars.Expand("move.exe \"{folder}\" --run {RUN} --why {reason}", v));
        // 不認得的、PowerShell 的大括號：原封不動
        Assert.Equal("powershell -c \"dir | % { $_.Name }\" {nope}", FlowVars.Expand("powershell -c \"dir | % { $_.Name }\" {nope}", v));
        Assert.Equal(new[] { "nope" }, FlowVars.Unknown("{folder} {nope} {NOPE}", v.Keys));
        var env = FlowVars.Environment(v);
        Assert.Equal("3", env["PET_RUN"]);
        Assert.Equal(@"\\share\出貨\A001", env["PET_FOLDER"]);

        // 第一次：run = 1、last_ok 空的；不是資料夾觸發：folder 空的
        var first = Vars(Flow("x"));
        Assert.Equal("1", first["run"]);
        Assert.Equal("", first["last_ok"]);
        Assert.Equal("", first["folder"]);
    }

    [Fact]
    public void ValuesFromThePreviousFlowComeAlongButCannotOverrideBuiltIns()
    {
        var extra = new Dictionary<string, string> { ["dest"] = "D:\\x", ["run"] = "999", ["after"] = "搬檔", ["after_status"] = "ok" };
        var v = FlowVars.Start(Flow("x"), new FlowState(), "after", DateTime.Now, extra);
        Assert.Equal("D:\\x", v["dest"]);
        Assert.Equal("1", v["run"]);
        Assert.Equal("搬檔", v["after"]);
        Assert.Equal("ok", v["after_status"]);
    }

    // ───────── 執行 ─────────

    [Fact]
    public async Task StepsRunInOrderAndPassValues()
    {
        var f = Flow("::pet set dest=D:\\A001", "notify.exe --to {dest} --run {run}", "log.exe {dest}");
        var fake = new Fake();
        var r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = fake.Run, DefaultFolder = "C:\\work" });
        Assert.Equal(FlowStatus.Ok, r.Status);
        Assert.Equal(3, fake.Calls.Count);
        Assert.Equal("notify.exe --to D:\\A001 --run 1", fake.Calls[1].Command);
        Assert.Equal("D:\\A001", fake.Calls[1].Env["PET_DEST"]);
        Assert.Equal("C:\\work", fake.Calls[1].Folder);
        Assert.Equal("D:\\A001", r.Vars["dest"]);
        Assert.Contains("dest=D:\\A001", FlowRunner.Detail(f, r, "manual", DateTime.Now));
    }

    [Fact]
    public async Task AFailureStopsTheFlowButAlwaysStepsStillRun()
    {
        var f = Flow("sync.exe FAIL", "notify.exe", "result-api {status} {failed_step}");
        f.Steps[2].Always = true;
        var fake = new Fake();
        var r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = fake.Run });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Equal("第1步", r.FailedStep);
        Assert.Equal(new[] { "sync.exe FAIL", "result-api failed 第1步" }, fake.Calls.Select(c => c.Command));
        Assert.Equal("前面的步驟失敗了", r.Steps[1].NotRun);
        Assert.StartsWith("第1步失敗", r.Summary);
        var log = FlowRunner.LogEntry(f, r, "folder", 1, DateTime.Now);
        Assert.Contains("資料夾有變化", log);
        Assert.Contains("沒有執行（前面的步驟失敗了）", log);
    }

    [Fact]
    public async Task SkipEndsQuietly()
    {
        var f = Flow("check.exe && ::pet skip 還沒有完成.txt", "sync.exe", "notify.exe");
        f.Steps[2].Always = true; // 略過的時候連「失敗了也執行」的步驟都不跑
        var fake = new Fake();
        var r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = fake.Run });
        Assert.Equal(FlowStatus.Skipped, r.Status);
        Assert.Equal("還沒有完成.txt", r.SkipReason);
        Assert.Single(fake.Calls);
        Assert.Equal("這次略過：還沒有完成.txt", r.Summary);
    }

    [Fact]
    public async Task RiskyStepsNeedYourOk()
    {
        var f = Flow("echo hi", "del /q old.txt");
        var fake = new Fake();
        // 自動開始時不能問：停下來等你確認
        var r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = fake.Run });
        Assert.Equal(FlowStatus.NeedsConfirm, r.Status);
        Assert.Equal("第2步", r.FailedStep);
        Assert.Contains("會刪除檔案或資料夾", r.Risks);
        Assert.Single(fake.Calls);
        Assert.Single(FlowRunner.RiskySteps(f));

        // 你不同意：停止
        fake.Calls.Clear();
        r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = fake.Run, Confirm = (_, _, _, _) => false });
        Assert.Equal(FlowStatus.Cancelled, r.Status);
        Assert.Single(fake.Calls);

        // 你同意了
        fake.Calls.Clear();
        r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = fake.Run, Confirm = (_, _, _, _) => true });
        Assert.Equal(FlowStatus.Ok, r.Status);
        Assert.Equal(2, fake.Calls.Count);

        // 參數的值讓指令變得有風險（設定時看不出來）：執行前用展開後的指令再檢查一次
        var g = Flow("::pet set cmd=del /q x", "{cmd}");
        Assert.Empty(FlowRunner.RiskySteps(g));
        fake.Calls.Clear();
        r = await FlowRunner.RunAsync(g, Vars(g), new FlowRunOptions { Run = fake.Run });
        Assert.Equal(FlowStatus.NeedsConfirm, r.Status);
    }

    [Fact]
    public async Task StoppingCancelsTheRest()
    {
        var f = Flow("a", "b");
        using var cts = new CancellationTokenSource();
        int n = 0;
        Task<CommandResult> Run(string c, string? d, CommandOptions o, CancellationToken ct)
        {
            n++;
            cts.Cancel();
            return Task.FromResult(new CommandResult { Cancelled = true, ExitCode = -1 });
        }
        var r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { Run = Run }, cts.Token);
        Assert.Equal(FlowStatus.Cancelled, r.Status);
        Assert.Equal(1, n);
        Assert.Equal("已停止", r.Steps[1].NotRun);
    }

    [Fact]
    public async Task RealCommandsTalkToEachOther()
    {
        // 真的執行（Windows 是 cmd、其他是 sh；這幾個指令兩邊都一樣）
        var f = Flow("echo ::pet set greeting=hello", "echo {greeting} {run}");
        var r = await FlowRunner.RunAsync(f, Vars(f), new FlowRunOptions { DefaultFolder = Path.GetTempPath() });
        Assert.Equal(FlowStatus.Ok, r.Status);
        Assert.Equal("hello 1", r.Steps[1].Result!.LastLine);

        var bad = Flow("exit 3", "echo never");
        r = await FlowRunner.RunAsync(bad, Vars(bad), new FlowRunOptions { DefaultFolder = Path.GetTempPath() });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Equal(3, r.Steps[0].Result!.ExitCode);
        Assert.Null(r.Steps[1].Result);
    }

    // ───────── 定時 ─────────

    [Fact]
    public void EveryNMinutes()
    {
        var t = new FlowTrigger { Kind = FlowTriggerKind.Schedule, EveryMinutes = 30 };
        var start = new DateTime(2026, 12, 5, 8, 0, 0);
        var s = new FlowState { Created = start.AddDays(-3), LastRun = start.AddHours(-5) };
        // 錯過的不補跑：從開啟的時候算起
        Assert.False(FlowSchedule.IsDue(t, s, start.AddMinutes(1), start));
        Assert.True(FlowSchedule.IsDue(t, s, start.AddMinutes(30), start));
        // 補跑：一開啟就跑
        t.CatchUp = true;
        Assert.True(FlowSchedule.IsDue(t, s, start.AddMinutes(1), start));
        // 剛跑過
        s.LastRun = start.AddMinutes(10);
        Assert.False(FlowSchedule.IsDue(t, s, start.AddMinutes(20), start));
        Assert.True(FlowSchedule.IsDue(t, s, start.AddMinutes(40), start));
        Assert.Equal(start.AddMinutes(40), FlowSchedule.Next(t, s, start.AddMinutes(20), start));
        Assert.Equal("每 30 分鐘", FlowSchedule.Describe(t));
        Assert.Equal("每 2 小時", FlowSchedule.Describe(new FlowTrigger { Kind = FlowTriggerKind.Schedule, EveryMinutes = 120 }));
    }

    [Fact]
    public void DailyAtTimes()
    {
        var t = new FlowTrigger { Kind = FlowTriggerKind.Schedule, At = FlowSchedule.SplitTimes("9:00, 13:30") , Days = new() { 1, 2, 3, 4, 5 } };
        Assert.Equal(new[] { "09:00", "13:30" }, t.At);
        Assert.Equal("週一到週五 09:00、13:30", FlowSchedule.Describe(t));
        var fri = new DateTime(2026, 12, 4); // 星期五
        var start = fri.AddHours(8);
        var s = new FlowState { Created = fri.AddDays(-10), LastRun = fri.AddDays(-1).AddHours(13.5) };
        Assert.False(FlowSchedule.IsDue(t, s, fri.AddHours(8.5), start));
        Assert.True(FlowSchedule.IsDue(t, s, fri.AddHours(9), start));
        s.LastRun = fri.AddHours(9);
        Assert.False(FlowSchedule.IsDue(t, s, fri.AddHours(12), start));
        Assert.True(FlowSchedule.IsDue(t, s, fri.AddHours(13.5).AddSeconds(5), start));
        // 週末不跑；下一次是星期一 09:00
        s.LastRun = fri.AddHours(13.5);
        var sat = fri.AddDays(1).AddHours(10);
        Assert.False(FlowSchedule.IsDue(t, s, sat, start));
        Assert.Equal(fri.AddDays(3).AddHours(9), FlowSchedule.Next(t, s, sat, start));

        // 電腦關著錯過了 09:00，10:00 才開：不補跑；勾了補跑就跑一次
        var mon = fri.AddDays(3);
        var late = mon.AddHours(10);
        Assert.False(FlowSchedule.IsDue(t, s, late.AddMinutes(1), late));
        t.CatchUp = true;
        Assert.True(FlowSchedule.IsDue(t, s, late.AddMinutes(1), late));
        // 剛好在 09:00 開機（開好的時候已經 09:00:30）也算
        t.CatchUp = false;
        Assert.True(FlowSchedule.IsDue(t, s, mon.AddHours(9).AddSeconds(40), mon.AddHours(9).AddSeconds(30)));

        // 今天 10:00 才建立的流程：今天 09:00 不算錯過
        var fresh = new FlowState { Created = mon.AddHours(10) };
        t.CatchUp = true;
        Assert.False(FlowSchedule.IsDue(t, fresh, mon.AddHours(10).AddMinutes(1), mon.AddHours(8)));

        Assert.Null(FlowSchedule.ParseTime("25:00"));
        Assert.Equal(new TimeSpan(7, 5, 0), FlowSchedule.ParseTime("7：05"));
        Assert.Equal("週末", FlowSchedule.DaysText(new[] { 6, 0 }));
        Assert.Equal("每週一、三", FlowSchedule.DaysText(new[] { 3, 1 }));
        Assert.Equal("每天", FlowSchedule.DaysText(Array.Empty<int>()));
    }

    // ───────── 資料夾 ─────────

    [Fact]
    public void FolderSignatureNoticesChanges()
    {
        var dir = Directory.CreateTempSubdirectory("flowtest").FullName;
        try
        {
            string? Sig(string? pattern = null, bool sub = true) => FolderSignature.Compute(dir, pattern, FlowTrigger.DefaultIgnore, sub);
            var empty = Sig();
            Assert.True(FolderSignature.IsEmpty(empty));
            File.WriteAllText(Path.Combine(dir, "a.pdf"), "1");
            var one = Sig();
            Assert.NotEqual(empty, one);
            Assert.Equal(1, FolderSignature.Count(one));
            Assert.Equal(one, Sig()); // 沒變

            // 只看 PDF：別的檔案變了不算
            var pdf = Sig("*.pdf;*.xlsx");
            File.WriteAllText(Path.Combine(dir, "note.txt"), "x");
            Assert.Equal(pdf, Sig("*.PDF;*.xlsx"));
            Assert.NotEqual(one, Sig());

            // Office 的暫存檔、下載到一半的檔案不算
            var before = Sig();
            File.WriteAllText(Path.Combine(dir, "~$報告.xlsx"), "lock");
            File.WriteAllText(Path.Combine(dir, "big.zip.crdownload"), "...");
            Assert.Equal(before, Sig());

            // 內容（大小）變了
            File.WriteAllText(Path.Combine(dir, "a.pdf"), "1234");
            Assert.NotEqual(before, Sig());

            // 子資料夾
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            var top = Sig(sub: false);
            File.WriteAllText(Path.Combine(dir, "sub", "b.pdf"), "2");
            Assert.Equal(top, Sig(sub: false));
            Assert.Equal(3, FolderSignature.Count(Sig()));

            Assert.Null(FolderSignature.Compute(Path.Combine(dir, "沒有這個"), null, null, true));
        }
        finally { Directory.Delete(dir, true); }

        Assert.True(FolderSignature.Matches("報告.PDF", "*.pdf"));
        Assert.True(FolderSignature.Matches("a.txt", ""));
        Assert.False(FolderSignature.Matches("a.txt", "*.pdf、*.xlsx"));
        Assert.True(FolderSignature.Matches("IMG_001.jpg", "IMG_???.jpg"));
    }

    // ───────── 存檔、匯入、檢查 ─────────

    [Fact]
    public void FlowsRoundTripAndImportWithoutClashing()
    {
        var a = Flow("robocopy \"{folder}\" \"\\\\server\\A001\" /E /XO");
        a.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Folder, Folder = @"D:\出貨\A001", Pattern = "*.pdf" };
        var b = Flow("notify.exe {after_status}");
        b.Trigger = new FlowTrigger { Kind = FlowTriggerKind.AfterFlow, AfterFlow = a.Id, When = "any" };
        var json = FlowStore.Serialize(new[] { a, b });
        Assert.Contains("\"kind\": \"folder\"", json);
        Assert.Contains("\"kind\": \"afterFlow\"", json);
        var back = FlowStore.Parse(json);
        Assert.Equal(@"D:\出貨\A001", back[0].Trigger.Folder);
        Assert.Equal(FlowTriggerKind.AfterFlow, back[1].Trigger.Kind);

        // 匯入到已經有同樣 id 的電腦：換新的 id，接在後面的參照也跟著換
        var imported = FlowStore.Import(json, new[] { a.Id, b.Id });
        Assert.NotEqual(a.Id, imported[0].Id);
        Assert.NotEqual(b.Id, imported[1].Id);
        Assert.Equal(imported[0].Id, imported[1].Trigger.AfterFlow);
        // 沒有衝突就保留原本的 id
        Assert.Equal(a.Id, FlowStore.Import(json, Array.Empty<string>())[0].Id);
    }

    [Fact]
    public void ProblemsAreExplained()
    {
        var f = new FlowDefinition { Trigger = new FlowTrigger { Kind = FlowTriggerKind.Schedule, At = new() { "9點" } } };
        var p = FlowStore.Problems(f);
        Assert.Contains("請幫流程取個名字", p);
        Assert.Contains("至少要有一個步驟", p);
        Assert.Contains(p, x => x.Contains("09:00"));
        Assert.Empty(FlowStore.Problems(Flow("echo ok")));

        // 互相接在後面：繞成一圈
        var a = Flow("a");
        var b = Flow("b");
        a.Trigger = new FlowTrigger { Kind = FlowTriggerKind.AfterFlow, AfterFlow = b.Id };
        b.Trigger = new FlowTrigger { Kind = FlowTriggerKind.AfterFlow, AfterFlow = a.Id };
        Assert.Contains(FlowStore.Problems(a, new[] { a, b }), x => x.Contains("一圈"));
        b.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Manual };
        Assert.Empty(FlowStore.Problems(a, new[] { a, b }));
        Assert.Equal("「測試」結束之後", FlowSchedule.Describe(new FlowTrigger { Kind = FlowTriggerKind.AfterFlow, AfterFlow = b.Id, When = "any" }, _ => "測試"));
    }

    [Fact]
    public void FlowJobsGoToTheRequestedPet()
    {
        var b = new JobBoard();
        b.AddWorker(1, acceptsAgents: true);
        b.AddWorker(2, acceptsAgents: false);
        b.PetOf = k => k == 2 ? "mochi" : "bobo";
        var job = b.Apply(new JobSignal("flow:x", JobKind.Flow, JobState.Working) { Title = "A001", Pet = "mochi", Group = "flow:x" })!;
        Assert.Equal(2, job.Worker);
        var any = b.Apply(new JobSignal("flow:y", JobKind.Flow, JobState.Working) { Title = "B", Pet = "" })!;
        Assert.Equal(1, any.Worker);
    }

    [Fact]
    public void FolderChangesStartTheFlowOnceTheyAreSettled()
    {
        var s = new FlowState();
        var c = new FolderChange();
        var t0 = new DateTime(2026, 3, 2, 9, 0, 0);

        // 第一次看到、是空的：只記下基準
        Assert.Equal(FolderDecision.Baseline, c.Decide(s, "0:aaaa", settled: false, t0, 30));
        Assert.Equal("0:aaaa", s.Signature);
        Assert.Equal(FolderDecision.None, c.Decide(s, "0:aaaa", settled: false, t0.AddMinutes(5), 30));
        Assert.Equal(FolderDecision.None, c.Decide(s, null, settled: true, t0.AddMinutes(5), 30)); // 找不到資料夾：什麼都不做

        // 通知之後已經安靜了 30 秒：馬上開始
        Assert.Equal(FolderDecision.Run, c.Decide(s, "3:bbbb", settled: true, t0.AddMinutes(6), 30));

        // 定時掃描看到變化：等一下再掃，一樣才開始；中間又變了就重新等
        s.Signature = "3:bbbb";
        var t1 = t0.AddMinutes(10);
        Assert.Equal(FolderDecision.Wait, c.Decide(s, "4:cccc", settled: false, t1, 30));
        Assert.Equal(t1.AddSeconds(30), c.RecheckAt);
        Assert.Equal(FolderDecision.Wait, c.Decide(s, "5:dddd", settled: false, t1.AddSeconds(30), 30));
        Assert.Equal(t1.AddSeconds(60), c.RecheckAt);
        Assert.Equal(FolderDecision.Run, c.Decide(s, "5:dddd", settled: false, t1.AddSeconds(60), 30));
        Assert.Null(c.Candidate);

        // 變回原本的樣子（例如檔案又被移走）：不開始
        Assert.Equal(FolderDecision.Wait, c.Decide(s, "9:eeee", settled: false, t1.AddMinutes(5), 30));
        Assert.Equal(FolderDecision.None, c.Decide(s, "3:bbbb", settled: false, t1.AddMinutes(6), 30));
        Assert.Null(c.Candidate);

        // 從來沒有基準、已經有檔案（第一次設定好時資料夾裡就有東西）：確認之後開始一次（一次性的整批）
        var fresh = new FlowState();
        var c2 = new FolderChange();
        Assert.Equal(FolderDecision.Wait, c2.Decide(fresh, "12:ffff", settled: false, t0, 0));
        Assert.Equal(FolderDecision.Run, c2.Decide(fresh, "12:ffff", settled: false, t0.AddSeconds(5), 0));
    }

    [Fact]
    public void TheDocsExampleRunsWithoutAsking()
    {
        // docs/FLOWS.md 的例子：自動開始時不能被當成有風險（展開參數之後也一樣）
        var vars = FlowVars.New();
        vars["folder"] = @"\\fileserver\上傳\A001";
        vars["run"] = "2";
        vars["status"] = "ok";
        foreach (var command in new[]
        {
            @"""C:\scripts\sync.bat"" ""{folder}"" ""\\erp\inbox\A001""",
            @"curl -fsS -X POST ""https://erp.example/api/upload-result"" -d ""folder={folder}&run={run}&status={status}""",
            @"powershell -NoProfile -ExecutionPolicy Bypass -File ""C:\scripts\notify.ps1"" -Run {run} -Status {status}",
        })
            Assert.Empty(CommandSafety.Risks(FlowVars.Expand(command, vars)));
        // 直接寫在步驟裡的搬移、鏡像要你確認
        Assert.NotEmpty(CommandSafety.Risks(@"robocopy ""{folder}"" D:\out /MIR"));
        Assert.NotEmpty(CommandSafety.Risks(@"echo {run} > D:\last.txt"));
    }

    // ───────── 交給寵物的檔案 ─────────

    [Fact]
    public async Task FilesGivenToThePetBecomeParameters()
    {
        var f = Flow("convert.exe {files} --list \"{files_list}\" --count {count} --in \"{folder}\"");
        f.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Files };
        var dir = Path.Combine(Path.GetTempPath(), "報價");
        var files = new[] { Path.Combine(dir, "a.xlsx"), Path.Combine(dir, "b 單.xlsx") };
        var v = FlowVars.Start(f, new FlowState(), "files", DateTime.Now, files: files, filesList: "list.txt");
        var fake = new Fake();
        var r = await FlowRunner.RunAsync(f, v, new FlowRunOptions { Run = fake.Run });
        Assert.Equal(FlowStatus.Ok, r.Status);
        Assert.Equal($"convert.exe \"{files[0]}\" \"{files[1]}\" --list \"list.txt\" --count 2 --in \"{dir}\"", fake.Calls[0].Command);
        Assert.Equal(files[0], fake.Calls[0].Env["PET_FILE"]);
        Assert.Equal("交給寵物的檔案", FlowVars.ReasonName("files"));
        Assert.Equal("拖檔案給寵物（*.xlsx），每個檔案各跑一次",
            FlowSchedule.Describe(new FlowTrigger { Kind = FlowTriggerKind.Files, Pattern = "*.xlsx", EachFile = true }));
    }

    [Fact]
    public async Task EachFileRunsSeparatelyAndOneFailureDoesNotStopTheRest()
    {
        var f = Flow("stamp.exe \"{file}\"");
        var files = new[] { "a.pdf", "FAIL.pdf", "c.pdf" }.Select(n => Path.Combine(Path.GetTempPath(), n)).ToArray();
        var fake = new Fake();
        var seen = new List<int>();
        var r = await FlowRunner.RunEachAsync(f, files,
            (file, i) => FlowVars.Start(f, new FlowState(), "files", DateTime.Now, files: new[] { file }),
            new FlowRunOptions { Run = fake.Run }, (i, _) => seen.Add(i));
        Assert.Equal(new[] { 0, 1, 2 }, seen);
        Assert.Equal(3, fake.Calls.Count);
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Equal("FAIL.pdf／第1步", r.FailedStep);
        Assert.Equal("3 個檔案：2 個完成、1 個失敗", r.Summary);
        Assert.Equal(new[] { 0, 1, 2 }, r.Steps.Select(x => x.Index));
        Assert.StartsWith("a.pdf／", r.Steps[0].Name);

        // 停止：後面的檔案不跑
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var stopped = await FlowRunner.RunEachAsync(f, files, (file, i) => Vars(f), new FlowRunOptions { Run = fake.Run }, cancel: cts.Token);
        Assert.Equal(FlowStatus.Cancelled, stopped.Status);
        Assert.Equal(3, fake.Calls.Count);
    }

    // ───────── 什麼時候叫你 ─────────

    [Fact]
    public void ChangedOnlyCallsWhenTheResultFlips()
    {
        // 每分鐘檢查一次 server：正常時不吵你，壞掉叫一次，一直壞著不再叫，恢復時說一聲
        Assert.Equal((JobState.Idle, (string?)null), FlowNotify.End("changed", null, FlowStatus.Ok));
        Assert.Equal((JobState.Idle, (string?)null), FlowNotify.End("changed", "ok", FlowStatus.Ok));
        Assert.Equal(JobState.Failed, FlowNotify.End("changed", "ok", FlowStatus.Failed).State);
        Assert.Equal(JobState.Failed, FlowNotify.End("changed", null, FlowStatus.Failed).State);
        Assert.Null(FlowNotify.End("changed", "failed", FlowStatus.Failed).State);
        Assert.Equal((JobState.Done, "恢復正常："), FlowNotify.End("changed", "failed", FlowStatus.Ok));
        // 其他設定
        Assert.Equal(JobState.Done, FlowNotify.End("always", "ok", FlowStatus.Ok).State);
        Assert.Equal(JobState.Idle, FlowNotify.End("failed", "failed", FlowStatus.Ok).State);
        Assert.Equal(JobState.Failed, FlowNotify.End("failed", "failed", FlowStatus.Failed).State);
        Assert.Equal(JobState.NeedsYou, FlowNotify.End("changed", "ok", FlowStatus.NeedsConfirm).State);
        Assert.Equal(JobState.Idle, FlowNotify.End("always", "ok", FlowStatus.Skipped).State);
        // 讀得回來
        var json = FlowStore.Serialize(new[] { new FlowDefinition { Name = "x", Notify = "changed", Background = true, Steps = { new FlowStep { Command = "a" } } } });
        var back = FlowStore.Parse(json)[0];
        Assert.Equal("changed", back.Notify);
        Assert.True(back.Background);
    }

    // ───────── 舊的「幫我跑指令」、腳本資料夾 ─────────

    [Fact]
    public void OldCommandsBecomeOneStepFlows()
    {
        var a = FlowStore.FromLegacyCommand("python watch.py", @"C:\s", 0, 0, autoStart: true, "changed", "bobo");
        Assert.Equal(FlowTriggerKind.Startup, a.Trigger.Kind);
        Assert.Equal("bobo", a.Pet);
        Assert.Equal("always", a.Notify);
        Assert.Equal(0, a.Steps[0].TimeoutMinutes);
        Assert.Equal(@"C:\s", a.Steps[0].Folder);
        var b = FlowStore.FromLegacyCommand("dotnet test", null, 15, 30, autoStart: false, "failed", "mochi");
        Assert.Equal(FlowTriggerKind.Schedule, b.Trigger.Kind);
        Assert.Equal(15, b.Trigger.EveryMinutes);
        Assert.Equal("failed", b.Notify);
        Assert.Equal("dotnet test", b.Name);
        Assert.Empty(FlowStore.Problems(b));
        var c = FlowStore.FromLegacyCommand("git pull", null, 0, 30, false, null, null);
        Assert.Equal(FlowTriggerKind.Manual, c.Trigger.Kind);
    }

    [Fact]
    public void ScriptsFolderIsListedAndScriptsBecomeFlows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "desktoppet-scripts", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "上傳"));
            Directory.CreateDirectory(Path.Combine(dir, "_lib"));
            File.WriteAllText(Path.Combine(dir, "備份.bat"), "@echo off");
            File.WriteAllText(Path.Combine(dir, "說明.txt"), "不是腳本");
            File.WriteAllText(Path.Combine(dir, "_共用.ps1"), "");
            File.WriteAllText(Path.Combine(dir, "上傳", "A001.ps1"), "");
            File.WriteAllText(Path.Combine(dir, "_lib", "x.py"), "");
            var list = ScriptLibrary.List(dir);
            Assert.Equal(new[] { ("備份", ""), ("A001", "上傳") }, list.Select(e => (e.Name, e.Group)));
            Assert.Empty(ScriptLibrary.List(Path.Combine(dir, "沒有這個資料夾")));

            var flow = ScriptLibrary.FlowFor(list[1].Path, "{files}")!;
            Assert.StartsWith("script-", flow.Id);
            Assert.Equal(flow.Id, ScriptLibrary.FlowFor(list[1].Path)!.Id);
            Assert.EndsWith("A001.ps1\" {files}", flow.Steps[0].Command);
            Assert.Equal(Path.Combine(dir, "上傳"), flow.Steps[0].Folder);
            Assert.Null(ScriptLibrary.FlowFor(Path.Combine(dir, "說明.txt")));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void FlowsAboutAFolderBelongToThePetLivingThere()
    {
        var home = Path.Combine(Path.GetTempPath(), "ERP 上傳");
        var watching = Flow("upload.exe");
        watching.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Folder, Folder = home + Path.DirectorySeparatorChar };
        var working = Flow("report.exe");
        working.Steps[0].Folder = home.ToUpperInvariant();
        var elsewhere = Flow("backup.exe");
        elsewhere.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Folder, Folder = Path.Combine(home, "子資料夾") };

        Assert.True(FlowFolders.IsAbout(watching, home));
        Assert.True(FlowFolders.IsAbout(working, home));
        Assert.False(FlowFolders.IsAbout(elsewhere, home));
        Assert.False(FlowFolders.IsAbout(Flow("x.exe"), home));
        Assert.False(FlowFolders.IsAbout(watching, ""));
        Assert.False(FlowFolders.Same("", ""));
    }

    [Fact]
    public void ThePetsFolderIsTheFolderParameter()
    {
        var home = Path.Combine(Path.GetTempPath(), "ERP 上傳");
        var files = new[] { Path.Combine(Path.GetTempPath(), "下載", "a.xlsx") };
        var f = Flow("x.exe");
        f.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Files };
        // 交給住在資料夾裡的寵物：{folder} 是牠的資料夾，不是檔案原本的資料夾
        Assert.Equal(home, FlowVars.Start(f, new FlowState(), "files", DateTime.Now, files: files, home: home)["folder"]);
        Assert.Equal(Path.GetDirectoryName(files[0]), FlowVars.Start(f, new FlowState(), "files", DateTime.Now, files: files)["folder"]);
        // 盯資料夾的流程：還是盯著的那個資料夾
        var watch = Flow("x.exe");
        watch.Trigger = new FlowTrigger { Kind = FlowTriggerKind.Folder, Folder = Path.GetTempPath() };
        Assert.Equal(Path.GetTempPath(), FlowVars.Start(watch, new FlowState(), "folder", DateTime.Now, home: home)["folder"]);
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Features.Flows;

public enum FlowStatus
{
    Ok,
    Failed,
    /// <summary>腳本說這次不用做（<c>::pet skip</c>）。</summary>
    Skipped,
    /// <summary>你停止了。</summary>
    Cancelled,
}

/// <summary>一個步驟的結果；沒有執行的話 <see cref="Result"/> 是 null、<see cref="NotRun"/> 說明原因。</summary>
public sealed record FlowStepResult(int Index, string Name, string Command, CommandResult? Result, string? NotRun);

public sealed record FlowResult
{
    public FlowStatus Status { get; init; }
    public List<FlowStepResult> Steps { get; init; } = new();
    /// <summary>執行完的參數（包含 <c>::pet set</c> 的值）。</summary>
    public Dictionary<string, string> Vars { get; init; } = FlowVars.New();
    public string? SkipReason { get; init; }
    /// <summary>第一個失敗的步驟名稱。</summary>
    public string? FailedStep { get; init; }
    public TimeSpan Duration { get; init; }
    /// <summary>每個檔案各跑一次：幾個檔案、幾個失敗、幾個略過（0 = 不是這種執行）。</summary>
    public int Files { get; init; }
    public int FilesFailed { get; init; }
    public int FilesSkipped { get; init; }

    /// <summary>一句話的結果。</summary>
    public string Summary => Files > 0 && Status is FlowStatus.Ok or FlowStatus.Failed or FlowStatus.Skipped
        ? $"{Files} 個檔案：" + string.Join("、", new[]
            {
                Files - FilesFailed - FilesSkipped > 0 ? $"{Files - FilesFailed - FilesSkipped} 個完成" : null,
                FilesFailed > 0 ? $"{FilesFailed} 個失敗" : null,
                FilesSkipped > 0 ? $"{FilesSkipped} 個略過" : null,
            }.Where(x => x != null))
        : Status switch
    {
        FlowStatus.Ok => Steps.LastOrDefault(s => s.Result != null)?.Result is { } r && r.LastLine.Length > 0
            ? "完成：" + Short(r.LastLine) : $"完成（{CommandRunner.Format(Duration)}）",
        FlowStatus.Failed => $"{FailedStep}失敗" + (Steps.FirstOrDefault(s => s.Name == FailedStep) is { } fs
            ? "：" + Short(fs.Result is { } fr ? CommandRunner.Summary(fr) : fs.NotRun ?? "") : ""),
        FlowStatus.Skipped => "這次略過" + (string.IsNullOrEmpty(SkipReason) ? "" : "：" + SkipReason),
        FlowStatus.Cancelled => "已停止",
        _ => "",
    };

    private static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;
}

/// <summary><see cref="FlowRunner.RunAsync"/> 的選項。</summary>
public sealed record FlowRunOptions
{
    /// <summary>怎麼執行一個指令（預設 <see cref="CommandRunner.RunAsync"/>；測試可以換掉）。</summary>
    public Func<string, string?, CommandOptions, CancellationToken, Task<CommandResult>>? Run { get; init; }
    /// <summary>開始某個步驟（index、步驟、展開後的指令）。</summary>
    public Action<int, FlowStep, string>? OnStep { get; init; }
    /// <summary>腳本對寵物說的話（進度、一句話、狀態；set／skip 由流程自己處理，不會送來）。背景執行緒。</summary>
    public Action<PetMarker>? OnMarker { get; init; }
    /// <summary>每一行一般的輸出（背景執行緒）。</summary>
    public Action<string>? OnLine { get; init; }
    /// <summary>每個步驟都有的環境變數（PET_… 另外加上）。</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }
    /// <summary>步驟沒有設定資料夾時在哪裡執行。</summary>
    public string? DefaultFolder { get; init; }
    /// <summary>某個環境變數存不存在（<see cref="FlowVars.ExpandCommand"/> 用；預設看這個行程的）。</summary>
    public Func<string, bool>? EnvDefined { get; init; }
    public Encoding? Fallback { get; init; }
    public Func<Process, string?>? Stop { get; init; }
    /// <summary>用名稱找金鑰（HTTP 步驟的 <c>{secret:名稱}</c>；null = 沒有這個金鑰）。</summary>
    public Func<string, string?>? Secret { get; init; }
    /// <summary>怎麼送出 HTTP 請求（預設 <see cref="HttpRunner.SendAsync"/>；測試可以換掉）。</summary>
    public Func<HttpCall, TimeSpan, CancellationToken, Task<HttpReply>>? Send { get; init; }
}

/// <summary>
/// 照順序執行流程的步驟：前一步失敗就停（勾了「失敗了也執行」的步驟還是會跑），
/// 腳本印 <c>::pet skip</c> 就安靜結束，<c>::pet set 名稱=值</c> 給後面的步驟用。
/// 指令是你自己寫的，做什麼由你負責；參數的值（檔名、腳本給的值）用 <see cref="FlowVars.ExpandCommand"/> 放進去，
/// 不能跳出原本的位置變成指令——放不進去的步驟不執行（算失敗）。
/// </summary>
public static class FlowRunner
{
    public static async Task<FlowResult> RunAsync(FlowDefinition flow, Dictionary<string, string> vars, FlowRunOptions? options = null, CancellationToken cancel = default)
    {
        options ??= new FlowRunOptions();
        var run = options.Run ?? CommandRunner.RunAsync;
        var sw = Stopwatch.StartNew();
        var steps = new List<FlowStepResult>();
        var gate = new object();
        string? failed = null, skip = null;
        bool cancelled = false;

        for (int i = 0; i < flow.Steps.Count; i++)
        {
            var step = flow.Steps[i];
            var name = step.DisplayName(i);
            if (cancelled || skip != null)
            {
                steps.Add(new FlowStepResult(i, name, step.Describe(), null, cancelled ? "已停止" : "這次略過"));
                continue;
            }
            if (failed != null && !step.Always)
            {
                steps.Add(new FlowStepResult(i, name, step.Describe(), null, "前面的步驟失敗了"));
                continue;
            }
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                steps.Add(new FlowStepResult(i, name, step.Describe(), null, "已停止"));
                continue;
            }

            lock (gate)
            {
                vars["status"] = failed == null ? "ok" : "failed";
                vars["failed_step"] = failed ?? "";
            }
            if (step.Http is { } http)
            {
                // 呼叫 API：不經過 cmd；參數依位置編碼（HttpTemplate），取出的值給後面的步驟
                HttpCall? call;
                string? why;
                lock (gate) call = HttpTemplate.Build(http, vars, options.Secret, out why);
                if (call == null)
                {
                    steps.Add(new FlowStepResult(i, name, step.Describe(), null, why));
                    failed ??= name;
                    continue;
                }
                options.OnStep?.Invoke(i, step, call.Display);
                CommandResult hr;
                Dictionary<string, string> got;
                try
                {
                    (hr, got) = await HttpRunner.RunAsync(http, call, options.Send, options.OnLine,
                        step.TimeoutMinutes > 0 ? TimeSpan.FromMinutes(step.TimeoutMinutes) : null, cancel);
                }
                catch (Exception ex)
                {
                    hr = new CommandResult { StartError = ex.Message, ExitCode = -1 };
                    got = new();
                }
                lock (gate)
                    foreach (var (k, v) in got)
                        if (!FlowVars.IsBuiltIn(k)) vars[k] = v;
                steps.Add(new FlowStepResult(i, name, call.Display, hr, null));
                if (hr.Cancelled || cancel.IsCancellationRequested) cancelled = true;
                else if (!hr.Succeeded) failed ??= name;
                continue;
            }

            string? command, problem;
            lock (gate) command = FlowVars.ExpandCommand(step.Command, vars, out problem, options.EnvDefined)?.Trim();
            if (command == null)
            {
                // 參數的值放進去會變成指令的一部分：不執行
                steps.Add(new FlowStepResult(i, name, step.Command, null, problem));
                failed ??= name;
                continue;
            }

            options.OnStep?.Invoke(i, step, command);
            Dictionary<string, string> snapshot;
            lock (gate) snapshot = new Dictionary<string, string>(vars, StringComparer.OrdinalIgnoreCase);
            var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (options.Environment != null) foreach (var (k, v) in options.Environment) env[k] = v;
            foreach (var (k, v) in FlowVars.Environment(snapshot)) env[k] = v;

            bool stepSkipped = false;
            void OnMarker(PetMarker m)
            {
                if (m.Set is { } kv)
                {
                    if (!FlowVars.IsBuiltIn(kv.Key)) lock (gate) vars[kv.Key] = kv.Value;
                    return;
                }
                if (m.Skip != null)
                {
                    lock (gate)
                    {
                        stepSkipped = true;
                        skip = m.Skip;
                    }
                    return;
                }
                try { options.OnMarker?.Invoke(m); } catch { }
            }

            var folder = FlowVars.Expand(step.Folder ?? "", snapshot).Trim();
            if (folder.Length == 0) folder = options.DefaultFolder ?? "";
            CommandResult r;
            try
            {
                r = await run(command, folder.Length == 0 ? null : folder, new CommandOptions
                {
                    Timeout = step.TimeoutMinutes > 0 ? TimeSpan.FromMinutes(step.TimeoutMinutes) : null,
                    Fallback = options.Fallback,
                    OnLine = options.OnLine,
                    OnMarker = OnMarker,
                    Environment = env,
                    Stop = options.Stop,
                }, cancel);
            }
            catch (Exception ex)
            {
                r = new CommandResult { StartError = ex.Message, ExitCode = -1 };
            }
            steps.Add(new FlowStepResult(i, name, command, r, null));
            if (r.Cancelled || cancel.IsCancellationRequested) cancelled = true;
            else if (stepSkipped) { /* 腳本說這次不用做：不管結束代碼 */ }
            else if (!r.Succeeded) failed ??= name;
        }

        var status = cancelled ? FlowStatus.Cancelled
            : skip != null && failed == null ? FlowStatus.Skipped
            : failed != null ? FlowStatus.Failed
            : FlowStatus.Ok;
        lock (gate)
        {
            return new FlowResult
            {
                Status = status,
                Steps = steps,
                Vars = new Dictionary<string, string>(vars, StringComparer.OrdinalIgnoreCase),
                SkipReason = skip,
                FailedStep = failed,
                Duration = sw.Elapsed,
            };
        }
    }

    /// <summary>
    /// 每個檔案各跑一次（拖檔案給寵物、<see cref="FlowTrigger.EachFile"/>）：一個檔案失敗不影響下一個；
    /// 停止時就不再繼續。步驟的名稱前面加上檔名。
    /// </summary>
    public static async Task<FlowResult> RunEachAsync(FlowDefinition flow, IReadOnlyList<string> files, Func<string, int, Dictionary<string, string>> varsFor,
        FlowRunOptions? options = null, Action<int, string>? onFile = null, CancellationToken cancel = default)
    {
        var sw = Stopwatch.StartNew();
        var steps = new List<FlowStepResult>();
        int failed = 0, skipped = 0, done = 0;
        string? failedStep = null;
        FlowStatus? stop = null;
        var vars = FlowVars.New();
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var name = Path.GetFileName(file);
            if (stop != null || cancel.IsCancellationRequested)
            {
                stop ??= FlowStatus.Cancelled;
                continue;
            }
            onFile?.Invoke(i, file);
            var r = await RunAsync(flow, varsFor(file, i), options, cancel);
            done++;
            vars = r.Vars;
            foreach (var st in r.Steps) steps.Add(st with { Index = steps.Count, Name = $"{name}／{st.Name}" });
            switch (r.Status)
            {
                case FlowStatus.Failed:
                    failed++;
                    failedStep ??= $"{name}／{r.FailedStep}";
                    break;
                case FlowStatus.Skipped:
                    skipped++;
                    break;
                case FlowStatus.Cancelled:
                    stop = FlowStatus.Cancelled;
                    break;
            }
        }
        var status = stop ?? (failed > 0 ? FlowStatus.Failed : skipped == done && done > 0 ? FlowStatus.Skipped : FlowStatus.Ok);
        return new FlowResult
        {
            Status = status,
            Steps = steps,
            Vars = vars,
            FailedStep = failedStep,
            Duration = sw.Elapsed,
            Files = files.Count,
            FilesFailed = failed,
            FilesSkipped = skipped,
        };
    }

    /// <summary>小卡的詳細內容：每個步驟的指令與最後幾行輸出。</summary>
    public static string Detail(FlowDefinition flow, FlowResult r, string reason, DateTime started, int maxLinesPerStep = 12)
    {
        var sb = new StringBuilder();
        sb.Append(FlowVars.ReasonName(reason)).Append("開始，").Append(started.ToString("HH:mm", CultureInfo.InvariantCulture))
          .Append("，花了 ").Append(CommandRunner.Format(r.Duration)).Append('\n');
        foreach (var s in r.Steps)
        {
            sb.Append('\n').Append(s.Index + 1).Append(". ").Append(s.Name).Append("：");
            if (s.Result == null)
            {
                sb.Append("沒有執行（").Append(s.NotRun).Append("）\n");
                continue;
            }
            sb.Append(CommandRunner.Summary(s.Result)).Append('\n');
            sb.Append("> ").Append(s.Command).Append('\n');
            var lines = s.Result.Tail.Split('\n');
            foreach (var line in lines.Skip(Math.Max(0, lines.Length - maxLinesPerStep)))
                if (line.Trim().Length > 0) sb.Append("  ").Append(line.TrimEnd()).Append('\n');
        }
        var custom = r.Vars.Where(kv => !FlowVars.IsBuiltIn(kv.Key)).ToList();
        if (custom.Count > 0)
        {
            sb.Append("\n參數：");
            sb.Append(string.Join("、", custom.Select(kv => $"{kv.Key}={FlowVars.Show(kv.Key, kv.Value)}")));
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>執行紀錄檔的一筆（給人看的文字）。</summary>
    public static string LogEntry(FlowDefinition flow, FlowResult r, string reason, int run, DateTime started)
    {
        var sb = new StringBuilder();
        sb.Append(started.ToString(FlowVars.TimeFormat, CultureInfo.InvariantCulture)).Append("  ")
          .Append(flow.Name).Append("  第 ").Append(run).Append(" 次  ").Append(FlowVars.ReasonName(reason))
          .Append("  → ").Append(r.Summary).Append("（").Append(CommandRunner.Format(r.Duration)).Append("）\n");
        foreach (var s in r.Steps)
        {
            sb.Append("    ").Append(s.Index + 1).Append(". ").Append(s.Name).Append("　");
            sb.Append(s.Result == null ? "沒有執行（" + s.NotRun + "）" : CommandRunner.Summary(s.Result) + $"（{CommandRunner.Format(s.Result.Duration)}）");
            sb.Append('\n');
            if (s.Result != null) sb.Append("       > ").Append(s.Command.Replace("\r", " ").Replace("\n", " ")).Append('\n');
        }
        return sb.ToString();
    }
}

/// <summary>流程結束時寵物要怎麼表現（什麼時候叫你）。</summary>
public static class FlowNotify
{
    /// <summary>
    /// 結束時的狀態；null = 不改（例如「結果和上次不一樣時叫我」又失敗了一次：還在冒汗的就繼續冒汗，你收掉了就不再吵你）。
    /// <paramref name="lastVerdict"/> 是上一次的成功或失敗（<see cref="FlowState.LastVerdict"/>，這次之前的）。
    /// </summary>
    public static (JobState? State, string? Prefix) End(string notify, string? lastVerdict, FlowStatus status) => status switch
    {
        FlowStatus.Ok => notify switch
        {
            "failed" => (JobState.Idle, null),
            "changed" => lastVerdict == "failed" ? (JobState.Done, "恢復正常：") : (JobState.Idle, null),
            _ => (JobState.Done, null),
        },
        FlowStatus.Failed => notify == "changed" && lastVerdict == "failed" ? (null, "還是失敗：") : (JobState.Failed, null),
        _ => (JobState.Idle, null),
    };
}

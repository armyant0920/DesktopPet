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
    /// <summary>你停止了，或不同意執行有風險的步驟。</summary>
    Cancelled,
    /// <summary>有風險的步驟要你確認（自動開始的時候不能問）。</summary>
    NeedsConfirm,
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
    /// <summary>第一個失敗（或要確認）的步驟名稱。</summary>
    public string? FailedStep { get; init; }
    /// <summary>要確認的步驟可能有的風險。</summary>
    public IReadOnlyList<string> Risks { get; init; } = Array.Empty<string>();
    public TimeSpan Duration { get; init; }

    /// <summary>一句話的結果。</summary>
    public string Summary => Status switch
    {
        FlowStatus.Ok => Steps.LastOrDefault(s => s.Result != null)?.Result is { } r && r.LastLine.Length > 0
            ? "完成：" + Short(r.LastLine) : $"完成（{CommandRunner.Format(Duration)}）",
        FlowStatus.Failed => $"{FailedStep}失敗" + (Steps.FirstOrDefault(s => s.Name == FailedStep)?.Result is { } fr ? "：" + Short(CommandRunner.Summary(fr)) : ""),
        FlowStatus.Skipped => "這次略過" + (string.IsNullOrEmpty(SkipReason) ? "" : "：" + SkipReason),
        FlowStatus.Cancelled => "已停止",
        FlowStatus.NeedsConfirm => $"「{FailedStep}」要你確認才能執行",
        _ => "",
    };

    private static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;
}

/// <summary><see cref="FlowRunner.RunAsync"/> 的選項。</summary>
public sealed record FlowRunOptions
{
    /// <summary>怎麼執行一個指令（預設 <see cref="CommandRunner.RunAsync"/>；測試可以換掉）。</summary>
    public Func<string, string?, CommandOptions, CancellationToken, Task<CommandResult>>? Run { get; init; }
    /// <summary>
    /// 有風險的步驟要不要執行：true 執行、false 你不同意（流程停止）、null 現在不能問（流程停下來等你確認）。
    /// 沒有設定 = null。
    /// </summary>
    public Func<int, FlowStep, string, IReadOnlyList<string>, bool?>? Confirm { get; init; }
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
    public Encoding? Fallback { get; init; }
    public Func<Process, string?>? Stop { get; init; }
}

/// <summary>
/// 照順序執行流程的步驟：前一步失敗就停（勾了「失敗了也執行」的步驟還是會跑），
/// 腳本印 <c>::pet skip</c> 就安靜結束，<c>::pet set 名稱=值</c> 給後面的步驟用。
/// 每個步驟執行前都用展開後的指令檢查風險（<see cref="CommandSafety"/>）。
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
        bool cancelled = false, needsConfirm = false;
        IReadOnlyList<string> risks = Array.Empty<string>();

        for (int i = 0; i < flow.Steps.Count; i++)
        {
            var step = flow.Steps[i];
            var name = step.DisplayName(i);
            string StepCommand() { lock (gate) return FlowVars.Expand(step.Command, vars).Trim(); }
            if (cancelled || needsConfirm || skip != null)
            {
                steps.Add(new FlowStepResult(i, name, step.Command, null, cancelled ? "已停止" : skip != null ? "這次略過" : "等你確認"));
                continue;
            }
            if (failed != null && !step.Always)
            {
                steps.Add(new FlowStepResult(i, name, step.Command, null, "前面的步驟失敗了"));
                continue;
            }
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                steps.Add(new FlowStepResult(i, name, step.Command, null, "已停止"));
                continue;
            }

            lock (gate)
            {
                vars["status"] = failed == null ? "ok" : "failed";
                vars["failed_step"] = failed ?? "";
            }
            var command = StepCommand();
            var stepRisks = CommandSafety.Risks(command);
            if (stepRisks.Count > 0)
            {
                var answer = options.Confirm?.Invoke(i, step, command, stepRisks);
                if (answer != true)
                {
                    if (answer == false) cancelled = true;
                    else
                    {
                        needsConfirm = true;
                        risks = stepRisks;
                        failed ??= name;
                    }
                    steps.Add(new FlowStepResult(i, name, command, null, answer == false ? "你沒有同意執行" : "要你確認才能執行"));
                    continue;
                }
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
            : needsConfirm ? FlowStatus.NeedsConfirm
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
                Risks = risks,
                Duration = sw.Elapsed,
            };
        }
    }

    /// <summary>還沒開始就看得出來的風險（設定裡寫死的指令；參數的值要執行時才知道）。</summary>
    public static List<(int Index, string Name, IReadOnlyList<string> Risks)> RiskySteps(FlowDefinition flow)
    {
        var list = new List<(int, string, IReadOnlyList<string>)>();
        for (int i = 0; i < flow.Steps.Count; i++)
            if (CommandSafety.Risks(flow.Steps[i].Command) is { Count: > 0 } r) list.Add((i, flow.Steps[i].DisplayName(i), r));
        return list;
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
                if (r.Status == FlowStatus.NeedsConfirm && s.Name == r.FailedStep)
                    sb.Append("   可能").Append(string.Join("、", r.Risks.Select(x => x.StartsWith("會", StringComparison.Ordinal) ? x[1..] : x))).Append('\n');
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
            sb.Append(string.Join("、", custom.Select(kv => $"{kv.Key}={kv.Value}")));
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

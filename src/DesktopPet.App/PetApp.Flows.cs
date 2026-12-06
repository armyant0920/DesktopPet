using System.Text;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Features.Flows;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.App;

/// <summary>
/// 流程：寵物只負責「什麼時候開始」和「照順序叫你的程式」，回報結果。
/// 觸發：定時、資料夾有變化（安靜幾秒之後；網路磁碟另外定時重新掃描）、接在別的流程後面、手動、DesktopPet 開啟時。
/// 要怎麼搬、寄給誰、寫進哪裡，都是你自己的腳本與 API 的事；寵物只把 <c>{folder}</c>、<c>{run}</c> 之類的事實交給它們。
/// 設定在 %APPDATA%\DesktopPet\flows.json，執行狀態在 %LOCALAPPDATA%\DesktopPet\flow-state.json，
/// 執行紀錄在 %LOCALAPPDATA%\DesktopPet\flow-runs-yyyy-MM.log。
/// </summary>
internal sealed partial class PetApp
{
    private List<FlowDefinition> _flows = new();
    private Dictionary<string, FlowState> _flowState = new();
    private readonly Dictionary<string, FlowRun> _flowRuns = new();
    private readonly Dictionary<string, FolderWatch> _folderWatches = new();
    /// <summary>排好要開始的（DesktopPet 開啟時的流程、接在後面的流程）。</summary>
    private readonly Dictionary<string, (DateTime At, string Reason, Dictionary<string, string>? Extra)> _flowDue = new();
    private DateTime _flowsStarted;
    private string? _flowsError;

    private static string FlowsFile => Path.Combine(AppPaths.RoamingData, "flows.json");
    private static string FlowStateFile => Path.Combine(AppPaths.LocalData, "flow-state.json");
    private static string FlowLogFile(DateTime t) => Path.Combine(AppPaths.LocalData, $"flow-runs-{t:yyyy-MM}.log");

    private static string FlowKey(FlowDefinition f) => "flow:" + f.Id;

    private sealed class FlowRun
    {
        public CancellationTokenSource? Cts;
        public bool Running;
        /// <summary>有風險的步驟在等你確認：自動觸發先不跑，直到你手動執行一次。</summary>
        public bool WaitingConfirm;
        /// <summary>執行中又被觸發（接在後面的流程）：結束之後再跑一次。</summary>
        public (string Reason, Dictionary<string, string>? Extra)? Again;
        public int Step, Steps;
        public string StepName = "";
        public volatile string? Latest;
        public string? Shown;
        public PetMarker? Marker;
        public volatile bool Talks;
        public DateTime Started;
        public DateTime Heartbeat;
        /// <summary>每個檔案各跑一次：第幾個、共幾個（進度條用）。</summary>
        public int FileIndex, FileCount;
        /// <summary>你叫哪一隻做的（寵物選單的「交給我做」、把檔案拖給牠）；null = 交給有空的寵物。</summary>
        public PetHost? By;
        /// <summary>上次怎麼開始的（小卡的「再跑一次」用同樣的檔案、同一隻寵物）。</summary>
        public FlowStart? Last;
    }

    /// <summary>一次執行怎麼開始：為什麼、前一個流程帶過來的值、交給寵物的檔案。</summary>
    private sealed record FlowStart(string Reason, Dictionary<string, string>? Extra = null, IReadOnlyList<string>? Files = null);

    /// <summary>腳本資料夾裡的腳本臨時變成的一步流程（不存進 flows.json）。</summary>
    private readonly Dictionary<string, FlowDefinition> _scriptFlows = new();

    /// <summary>盯著一個資料夾：檔案系統的通知（本機）＋定時重新掃描（網路磁碟不一定有通知）。</summary>
    private sealed class FolderWatch : IDisposable
    {
        public required string Config;
        public FileSystemWatcher? Watcher;
        /// <summary>有通知進來、還沒掃描。</summary>
        public volatile bool Dirty = true;
        /// <summary>最後一個通知的時間（ticks）。</summary>
        public long LastEvent;
        public DateTime NextScan = DateTime.MinValue;
        public bool Scanning;
        /// <summary>要不要開始（定時掃描看到的變化要再確認一次）。</summary>
        public readonly FolderChange Change = new();
        public string? Error;
        public DateTime NextWatcherTry;

        public void Dispose()
        {
            Watcher?.Dispose();
            Watcher = null;
        }
    }

    // ───────── 開始／結束 ─────────

    private void StartFlows()
    {
        _flowsStarted = DateTime.Now;
        LoadFlows();
        MigrateCommands();
        int i = 0;
        foreach (var f in _flows.Where(f => f.Enabled && f.Trigger.Kind == FlowTriggerKind.Startup && !StateOf(f).Finished))
            _flowDue[f.Id] = (DateTime.Now.AddSeconds(5 + 2 * i++), "startup", null);
        if (_flows.Count > 0) Log.Info($"流程：{_flows.Count} 個（{_flows.Count(f => f.Enabled)} 個啟用）");
    }

    private void LoadFlows()
    {
        try
        {
            _flows = FlowStore.LoadFlows(FlowsFile);
            _flowsError = null;
        }
        catch (Exception ex)
        {
            // 看不懂的檔案先備份起來，不要蓋掉（可能是你手動改壞的）
            _flows = new();
            _flowsError = ex.Message;
            try { File.Copy(FlowsFile, FlowsFile + $".bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: false); }
            catch (Exception copy) { Log.Error("備份流程檔", copy); }
            Log.Warn($"流程檔看不懂（已備份成 flows.json.bad-…）：{ex.Message}");
            ShowBalloon("流程設定讀不出來", "flows.json 的格式有問題，已經備份成 flows.json.bad-…。流程先停下來，請檢查檔案。", ToolTipIcon.Warning);
        }
        _flowState = FlowStore.LoadState(FlowStateFile);
        foreach (var f in _flows) StateOf(f);
    }

    private FlowState StateOf(FlowDefinition f)
    {
        if (!_flowState.TryGetValue(f.Id, out var s)) _flowState[f.Id] = s = new FlowState { Created = DateTime.Now };
        return s;
    }

    private void SaveFlows()
    {
        try { FlowStore.SaveFlows(FlowsFile, _flows); _flowsError = null; }
        catch (Exception ex) { Log.Error("儲存流程", ex); }
        SaveFlowState();
        _flowManager?.RefreshList();
    }

    private void SaveFlowState()
    {
        try
        {
            foreach (var id in _flowState.Keys.Where(id => _flows.All(f => f.Id != id)).ToList()) _flowState.Remove(id);
            FlowStore.SaveState(FlowStateFile, _flowState);
        }
        catch (Exception ex) { Log.Error("儲存流程狀態", ex); }
    }

    private void ShutdownFlows()
    {
        foreach (var r in _flowRuns.Values) r.Cts?.Cancel();
        _flowManager?.Close();
        foreach (var w in _folderWatches.Values) w.Dispose();
        _folderWatches.Clear();
        SaveFlowState();
    }

    // ───────── 每秒 ─────────

    private void FlowTick()
    {
        var now = DateTime.Now;
        foreach (var f in _flows.ToList())
        {
            var run = _flowRuns.GetValueOrDefault(f.Id);
            if (run is { Running: true })
            {
                ShowFlowProgress(f, run, now);
                continue;
            }
            if (!f.Enabled || StateOf(f).Finished || run is { WaitingConfirm: true }) continue;

            if (_flowDue.TryGetValue(f.Id, out var due) && now >= due.At)
            {
                _flowDue.Remove(f.Id);
                RunFlow(f, due.Reason, due.Extra);
                continue;
            }
            switch (f.Trigger.Kind)
            {
                case FlowTriggerKind.Schedule when FlowSchedule.IsDue(f.Trigger, StateOf(f), now, _flowsStarted):
                    RunFlow(f, "schedule");
                    break;
                case FlowTriggerKind.Folder:
                    WatchFolder(f, now);
                    break;
            }
        }
        // 刪掉、停用、改成別種觸發、只做一次而且做完了的流程：不用再盯資料夾
        foreach (var id in _folderWatches.Keys.ToList())
            if (_flows.FirstOrDefault(f => f.Id == id) is not { Enabled: true, Trigger.Kind: FlowTriggerKind.Folder } still || StateOf(still).Finished)
            {
                _folderWatches[id].Dispose();
                _folderWatches.Remove(id);
            }
    }

    private static string FolderConfig(FlowTrigger t) => $"{t.Folder}|{t.Pattern}|{t.Ignore}|{t.Subfolders}";

    private void WatchFolder(FlowDefinition f, DateTime now)
    {
        var t = f.Trigger;
        var config = FolderConfig(t);
        if (!_folderWatches.TryGetValue(f.Id, out var w) || w.Config != config)
        {
            w?.Dispose();
            _folderWatches[f.Id] = w = new FolderWatch { Config = config };
        }
        var folder = Environment.ExpandEnvironmentVariables(t.Folder ?? "");
        if (w.Watcher == null && now >= w.NextWatcherTry)
        {
            w.NextWatcherTry = now.AddMinutes(1);
            try
            {
                if (Directory.Exists(folder))
                {
                    var fsw = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = t.Subfolders,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    var watch = w;
                    void Touched(object? _, EventArgs __)
                    {
                        watch.Dirty = true;
                        Interlocked.Exchange(ref watch.LastEvent, DateTime.Now.Ticks);
                    }
                    fsw.Created += Touched;
                    fsw.Changed += Touched;
                    fsw.Deleted += Touched;
                    fsw.Renamed += Touched;
                    fsw.Error += (_, e) =>
                    {
                        // 通知太多、網路斷了：之後重新建立，並馬上掃描一次
                        watch.Dirty = true;
                        _ui.Post(_ => { if (!_disposed) { watch.Dispose(); watch.NextWatcherTry = DateTime.Now; } }, null);
                    };
                    fsw.EnableRaisingEvents = true;
                    w.Watcher = fsw;
                }
            }
            catch (Exception ex)
            {
                // 有些網路磁碟不支援通知：只靠定時重新掃描
                Log.Warn($"流程「{f.Name}」沒辦法收到資料夾的通知（只靠定時重新掃描）：{ex.Message}");
            }
        }
        if (w.Scanning) return;

        var quiet = TimeSpan.FromSeconds(Math.Max(0, t.QuietSeconds));
        var lastEvent = new DateTime(Interlocked.Read(ref w.LastEvent));
        bool fromEvents = w.Dirty && now - lastEvent >= quiet;
        bool periodic = now >= w.NextScan;
        if (!fromEvents && !periodic) return;

        w.Dirty = false;
        w.Scanning = true;
        bool settled = fromEvents && Interlocked.Read(ref w.LastEvent) != 0; // 通知之後已經安靜了一段時間：不用再確認
        var pattern = t.Pattern;
        var ignore = t.Ignore;
        bool sub = t.Subfolders;
        Task.Run(() => FolderSignature.Compute(folder, pattern, ignore, sub)).ContinueWith(task =>
        {
            var sig = task.IsCompletedSuccessfully ? task.Result : null;
            _ui.Post(_ =>
            {
                if (_disposed) return;
                w.Scanning = false;
                w.NextScan = DateTime.Now.AddMinutes(t.RescanMinutes > 0 ? t.RescanMinutes : 60);
                if (_folderWatches.GetValueOrDefault(f.Id) != w || !_flows.Contains(f)) return;
                OnFolderScanned(f, w, sig, settled);
            }, null);
        }, TaskScheduler.Default);
    }

    private void OnFolderScanned(FlowDefinition f, FolderWatch w, string? sig, bool settled)
    {
        w.Error = sig == null ? "找不到資料夾或沒有權限" : null;
        if (_flowRuns.GetValueOrDefault(f.Id) is { Running: true }) return; // 執行中的變化：結束時重新記下
        switch (w.Change.Decide(StateOf(f), sig, settled, DateTime.Now, f.Trigger.QuietSeconds))
        {
            case FolderDecision.Baseline:
                SaveFlowState();
                break;
            case FolderDecision.Wait:
                w.NextScan = w.Change.RecheckAt;
                break;
            case FolderDecision.Run:
                RunFlow(f, "folder");
                break;
        }
    }

    /// <summary>執行中：每秒把最新的步驟、輸出、腳本說的話交給寵物。</summary>
    private void ShowFlowProgress(FlowDefinition f, FlowRun run, DateTime now)
    {
        PetMarker? m;
        lock (run)
        {
            m = run.Marker;
            run.Marker = null;
        }
        var key = FlowKey(f);
        if (m != null)
        {
            double? progress = m.Progress is { } p ? Overall(run, run.Step, p) : null;
            _jobs.Apply(new JobSignal(key, JobKind.Flow, m.State) { Text = m.Text, Progress = progress, Title = m.Title });
            run.Heartbeat = now;
        }
        else if (!run.Talks && run.Latest is { } line && !ReferenceEquals(line, run.Shown))
        {
            run.Shown = line;
            _jobs.Apply(new JobSignal(key, JobKind.Flow, null) { Text = $"{run.StepName}：{ClaudeHooks.FirstLine(line, 50)}" });
            run.Heartbeat = now;
        }
        else if (now - run.Heartbeat > TimeSpan.FromHours(1))
        {
            // 很久的步驟：讓看板知道還在做（不然會當作沒人管的工作收掉）
            _jobs.Apply(new JobSignal(key, JobKind.Flow, null));
            run.Heartbeat = now;
        }
    }

    // ───────── 執行 ─────────

    /// <summary>
    /// 開始一個流程。<paramref name="manual"/> = 你叫的：有風險的步驟會先問你；
    /// 自動開始的（定時、資料夾、接在後面、開啟時）不能問，有風險的步驟就停下來等你。
    /// </summary>
    private void RunFlow(FlowDefinition f, string reason, Dictionary<string, string>? extra = null, bool manual = false, PetHost? by = null)
        => StartFlow(f, new FlowStart(reason, extra), manual, by);

    private async void StartFlow(FlowDefinition f, FlowStart start, bool manual, PetHost? by)
    {
        var reason = start.Reason;
        var extra = start.Extra;
        var files = start.Files;
        if (f.Steps.Count == 0) return;
        // 和某個資料夾有關的流程：交給住在那個資料夾裡的寵物（牠是那個資料夾的管家）
        by ??= KeeperOf(f);
        if (!_flowRuns.TryGetValue(f.Id, out var run)) _flowRuns[f.Id] = run = new FlowRun();
        if (run.Running)
        {
            if (!manual && reason == "after") run.Again = (reason, extra);
            return;
        }
        var key = FlowKey(f);
        var state = StateOf(f);
        var now = DateTime.Now;

        // 自動開始、設定裡就看得出有風險：不跑，叫你來確認（每次都要你同意）
        if (!manual && FlowRunner.RiskySteps(f) is { Count: > 0 } risky)
        {
            run.WaitingConfirm = true;
            state.LastRun = now;
            SaveFlowState();
            _jobs.Apply(new JobSignal(key, JobKind.Flow, JobState.NeedsYou)
            {
                Title = f.Name, Pet = f.Pet ?? "", Group = key,
                Text = $"「{risky[0].Name}」要你確認才能執行",
                Detail = $"{FlowVars.ReasonName(reason)}該開始了，但這些步驟可能有風險，自動開始時不會執行：\n\n"
                    + string.Join("\n", risky.Select(x => $"{x.Index + 1}. {x.Name}：可能{string.Join("、", x.Risks.Select(Trim會))}"))
                    + "\n\n按「執行（會先確認）」，每個有風險的步驟都會先問你。也可以把指令寫進腳本檔，流程裡只寫「執行這個腳本」。",
            });
            return;
        }

        run.Running = true;
        run.WaitingConfirm = false;
        run.Again = null;
        run.Cts = new CancellationTokenSource();
        run.Started = now;
        run.Heartbeat = now;
        run.Step = 0;
        run.Steps = f.Steps.Count;
        run.StepName = f.Steps[0].DisplayName(0);
        run.Latest = run.Shown = null;
        run.Talks = false;
        run.By = by is { } b && _pets.Contains(b) ? b : null;
        run.Last = start;
        run.FileIndex = 0;
        run.FileCount = files != null && f.Trigger.EachFile && files.Count > 1 ? files.Count : 0;
        lock (run) run.Marker = null;
        state.LastRun = now;
        SaveFlowState();

        var filesList = files is { Count: > 0 } ? WriteFilesList(f, files, now) : null;
        // 住在資料夾裡的寵物做的：{folder} 是牠的資料夾，步驟沒指定資料夾時也在那裡執行
        var home = run.By is { Pet.IsResident: true } keeper ? keeper.Entry.Home : null;
        var vars = FlowVars.Start(f, state, reason, now, extra, files, filesList, home);
        int runNumber = state.Runs + 1;
        // 背景執行：跑的時候不讓寵物擺出在忙的樣子（之前還沒收掉的結果照樣更新文字）
        _jobs.Apply(new JobSignal(key, JobKind.Flow, f.Background ? null : JobState.Working)
        {
            Title = f.Name, Pet = run.By?.Pet.Def.Id ?? f.Pet ?? "", Group = key, Progress = 0,
            Text = $"開始（{FlowVars.ReasonName(reason)}）" + (files is { Count: > 0 } ? $"：{files.Count} 個檔案" : ""),
            Detail = $"{FlowVars.ReasonName(reason)}開始，{now:HH:mm}\n\n" + string.Join("\n", f.Steps.Select((s, i) => $"{i + 1}. {s.DisplayName(i)}\n> {s.Command}")),
        }, f.Background ? null : run.By?.WorkerKey);
        Log.Info($"流程「{f.Name}」開始（{FlowVars.ReasonName(reason)}，第 {runNumber} 次）" + (files is { Count: > 0 } ? $"，{files.Count} 個檔案" : ""));

        var folder = (f.Trigger.Kind == FlowTriggerKind.Folder || files is { Count: > 0 } || home != null) && vars.GetValueOrDefault("folder") is { Length: > 0 } wf && Directory.Exists(wf)
            ? wf : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var options = new FlowRunOptions
        {
            Environment = CommandEnvironment(),
            Fallback = ConsoleEncoding.Value,
            Stop = ProcessTree.StopSparingWindows,
            DefaultFolder = folder,
            OnStep = (i, step, command) => _ui.Post(_ =>
            {
                if (_disposed || !run.Running) return;
                run.Step = i;
                run.StepName = step.DisplayName(i);
                run.Talks = false;
                run.Latest = run.Shown = null;
                var where = run.FileCount > 0 ? $"第 {run.FileIndex + 1}/{run.FileCount} 個檔案，" : "";
                _jobs.Apply(new JobSignal(key, JobKind.Flow, f.Background ? null : JobState.Working)
                {
                    Text = $"{where}步驟 {i + 1}/{run.Steps}：{run.StepName}", Progress = Overall(run, i, 0),
                });
            }, null),
            OnLine = line => { if (line.Trim().Length > 0) run.Latest = line.Trim(); },
            OnMarker = m =>
            {
                lock (run) run.Marker = Merge(run.Marker, m);
                if (m.Text != null) run.Talks = true;
                if (m.State != null) _ui.Post(_ => { if (!_disposed && run.Running) ShowFlowProgress(f, run, DateTime.Now); }, null);
            },
            Confirm = !manual ? null : (i, step, command, risks) =>
            {
                bool? answer = null;
                _ui.Send(_ => answer = AskTopmost(
                    $"流程「{f.Name}」的{step.DisplayName(i)}要執行：\n\n{command}\n\n這個指令可能：\n・{string.Join("\n・", risks)}\n\n確定要執行嗎？（按「否」流程會停下來）",
                    "確認執行流程的步驟", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes, null);
                return answer;
            },
        };

        FlowResult r;
        try
        {
            if (run.FileCount > 0)
                r = await FlowRunner.RunEachAsync(f, files!, (file, _) => FlowVars.Start(f, state, reason, now, extra, new[] { file }, filesList),
                    options, (i, _) => _ui.Post(_ => run.FileIndex = i, null), run.Cts.Token);
            else
                r = await FlowRunner.RunAsync(f, vars, options, run.Cts.Token);
        }
        catch (Exception ex)
        {
            Log.Error($"流程「{f.Name}」", ex);
            r = new FlowResult { Status = FlowStatus.Failed, FailedStep = "流程", Duration = DateTime.Now - now };
        }
        finally
        {
            run.Running = false;
        }
        if (_disposed) return;
        FinishFlow(f, run, r, reason, runNumber, now);
    }

    /// <summary>整個流程的進度（每個檔案各跑一次時，算進第幾個檔案）。</summary>
    private static double Overall(FlowRun run, int step, double within)
    {
        double p = run.Steps > 0 ? (step + Math.Clamp(within, 0, 1)) / run.Steps : 0;
        return run.FileCount > 0 ? (run.FileIndex + p) / run.FileCount : p;
    }

    /// <summary>交給寵物的檔案寫成清單（一行一個，UTF-8），給 {files_list}；一週前的清單順便清掉。</summary>
    private static string? WriteFilesList(FlowDefinition f, IReadOnlyList<string> files, DateTime now)
    {
        try
        {
            var dir = Path.Combine(AppPaths.LocalData, "flow-files");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.EnumerateFiles(dir, "*.txt"))
                if (now - File.GetLastWriteTime(old) > TimeSpan.FromDays(7)) try { File.Delete(old); } catch { }
            var path = Path.Combine(dir, $"{SafeFileName(f.Name)}-{now:yyyyMMdd-HHmmss-fff}.txt");
            File.WriteAllLines(path, files, new UTF8Encoding(false));
            return path;
        }
        catch (Exception ex)
        {
            Log.Error("寫檔案清單", ex);
            return null;
        }
    }

    private static string Trim會(string r) => r.StartsWith("會", StringComparison.Ordinal) ? r[1..] : r;

    private void FinishFlow(FlowDefinition f, FlowRun run, FlowResult r, string reason, int runNumber, DateTime started)
    {
        var state = StateOf(f);
        var lastVerdict = state.LastVerdict;
        if (r.Status is FlowStatus.Ok or FlowStatus.Failed) state.LastVerdict = r.Status == FlowStatus.Ok ? "ok" : "failed";
        state.LastResult = r.Status.ToString().ToLowerInvariant();
        state.LastSummary = r.Summary;
        if (r.Status == FlowStatus.Ok)
        {
            state.Runs++;
            state.LastOk = started;
            if (f.Once) state.Finished = true;
        }
        if (r.Status == FlowStatus.NeedsConfirm) run.WaitingConfirm = true;
        SaveFlowState();
        Log.Info($"流程「{f.Name}」：{r.Summary}");
        try
        {
            Directory.CreateDirectory(AppPaths.LocalData);
            File.AppendAllText(FlowLogFile(started), FlowRunner.LogEntry(f, r, reason, runNumber, started) + "\n", Encoding.UTF8);
        }
        catch (Exception ex) { Log.Error("寫流程紀錄", ex); }

        // 資料夾的流程：執行完的樣子當作新的基準（執行中搬進來的檔案也算處理過了；略過、等你確認的不算）
        if (f.Trigger.Kind == FlowTriggerKind.Folder && r.Status is FlowStatus.Ok or FlowStatus.Failed or FlowStatus.Cancelled)
        {
            var t = f.Trigger;
            var folder = Environment.ExpandEnvironmentVariables(t.Folder ?? "");
            if (_folderWatches.TryGetValue(f.Id, out var w)) w.Scanning = true;
            Task.Run(() => FolderSignature.Compute(folder, t.Pattern, t.Ignore, t.Subfolders)).ContinueWith(task =>
            {
                var sig = task.IsCompletedSuccessfully ? task.Result : null;
                _ui.Post(_ =>
                {
                    if (_disposed) return;
                    if (sig != null) state.Signature = sig;
                    if (_folderWatches.TryGetValue(f.Id, out var w2))
                    {
                        w2.Scanning = false;
                        w2.Dirty = false;
                        w2.Change.Clear();
                        w2.NextScan = DateTime.Now.AddMinutes(t.RescanMinutes > 0 ? t.RescanMinutes : 60);
                    }
                    SaveFlowState();
                }, null);
            }, TaskScheduler.Default);
        }

        // 什麼時候叫你：每次、失敗時、結果和上次不一樣時（null = 狀態不變：還在叫的繼續，收掉了就不再吵你）
        var (end, prefix) = FlowNotify.End(f.Notify, lastVerdict, r.Status);
        bool calls = end is JobState.Done or JobState.Failed or JobState.NeedsYou;
        var by = run.By is { } b && _pets.Contains(b) && calls ? b : null;
        _jobs.Apply(new JobSignal(FlowKey(f), JobKind.Flow, end)
        {
            Title = f.Name, Pet = run.By?.Pet.Def.Id ?? f.Pet ?? "", Text = prefix + r.Summary, Progress = null,
            Detail = FlowRunner.Detail(f, r, reason, started),
        }, by?.WorkerKey);

        // 接在後面的流程
        if (r.Status is FlowStatus.Ok or FlowStatus.Failed)
        {
            var status = r.Status == FlowStatus.Ok ? "ok" : "failed";
            foreach (var next in _flows.Where(x => x.Enabled && x.Trigger.Kind == FlowTriggerKind.AfterFlow && x.Trigger.AfterFlow == f.Id))
            {
                if (!(next.Trigger.When == "any" || next.Trigger.When == status)) continue;
                if (StateOf(next).Finished) continue;
                var extra = FlowVars.New();
                foreach (var (k, v) in r.Vars) if (!FlowVars.IsBuiltIn(k)) extra[k] = v;
                extra["after"] = f.Name;
                extra["after_status"] = status;
                if (_flowRuns.GetValueOrDefault(next.Id) is { Running: true } busy) busy.Again = ("after", extra);
                else _flowDue[next.Id] = (DateTime.Now, "after", extra);
            }
        }
        if (run.Again is { } again && f.Enabled && !state.Finished)
        {
            run.Again = null;
            _flowDue[f.Id] = (DateTime.Now.AddSeconds(1), again.Reason, again.Extra);
        }
    }

    private void StopFlow(FlowDefinition f)
    {
        if (_flowRuns.GetValueOrDefault(f.Id) is { Running: true } run) run.Cts?.Cancel();
    }

    // ───────── 小卡、選單 ─────────

    private FlowDefinition? FlowOfJob(Job job)
    {
        if (job.Kind != JobKind.Flow || !job.Key.StartsWith("flow:", StringComparison.Ordinal)) return null;
        var id = job.Key[5..];
        return _flows.FirstOrDefault(f => f.Id == id) ?? _scriptFlows.GetValueOrDefault(id);
    }

    private void AddFlowCardActions(Job job, List<(string, Action)> list)
    {
        if (FlowOfJob(job) is not { } f) return;
        void Hide() => _card?.Hide();
        var run = _flowRuns.GetValueOrDefault(f.Id);
        if (run is { Running: true }) list.Add(("停止", () => StopFlow(f)));
        else
        {
            var label = FlowRunner.RiskySteps(f).Count > 0 || run is { WaitingConfirm: true } ? "執行（會先確認）" : "再跑一次";
            // 同樣的檔案、同一隻寵物再跑一次
            if (run?.Last is { Files.Count: > 0 } last) list.Add((label, () => StartFlow(f, last with { Extra = null }, manual: true, run.By)));
            else list.Add((label, () => RunNow(f, run?.By)));
        }
        if (_flows.Contains(f)) list.Add(("修改流程…", () => { Hide(); EditFlow(f); }));
        list.Add(("執行紀錄", () => OpenFlowLog()));
    }

    /// <summary>系統匣的「流程」。</summary>
    private ToolStripMenuItem FlowsTrayMenu()
    {
        var menu = new ToolStripMenuItem("流程");
        menu.DropDownOpening += (_, _) => FillFlowsTrayMenu(menu);
        menu.DropDownItems.Add(new ToolStripMenuItem("…"));
        return menu;
    }

    private void FillFlowsTrayMenu(ToolStripMenuItem menu)
    {
        menu.DropDownItems.Clear();
        menu.DropDownItems.Add(Item("管理流程…", ShowFlowManager));
        menu.DropDownItems.Add(new ToolStripSeparator());
        if (_flowsError != null)
            menu.DropDownItems.Add(new ToolStripMenuItem("⚠ flows.json 讀不出來（已備份）") { Enabled = false });
        if (_flows.Count == 0)
            menu.DropDownItems.Add(new ToolStripMenuItem("（還沒有流程）") { Enabled = false });
        foreach (var flow in _flows)
        {
            var f = flow;
            var run = _flowRuns.GetValueOrDefault(f.Id);
            var mi = new ToolStripMenuItem(FlowMenuLine(f, run));
            mi.DropDownItems.Add(new ToolStripMenuItem(FlowStatusLine(f, run)) { Enabled = false });
            mi.DropDownItems.Add(new ToolStripSeparator());
            if (run is { Running: true }) mi.DropDownItems.Add(Item("停止", () => StopFlow(f)));
            else mi.DropDownItems.Add(Item(RunLabel(f), () => RunNow(f, null)));
            mi.DropDownItems.Add(Item("修改…", () => EditFlow(f)));
            var enabled = Item("啟用（自動開始）", () => ToggleFlow(f));
            enabled.Checked = f.Enabled;
            mi.DropDownItems.Add(enabled);
            mi.DropDownItems.Add(Item("重設（下次當作第一次）…", () => ResetFlow(f)));
            mi.DropDownItems.Add(Item("匯出…", () => ExportFlows(new[] { f })));
            mi.DropDownItems.Add(Item("刪除…", () => DeleteFlow(f)));
            menu.DropDownItems.Add(mi);
        }
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(Item("新增流程…", () => EditFlow(null)));
        menu.DropDownItems.Add(Item("匯入流程…", ImportFlows));
        if (_flows.Count > 1) menu.DropDownItems.Add(Item("全部匯出…", () => ExportFlows(_flows)));
        menu.DropDownItems.Add(Item("打開執行紀錄", OpenFlowLog));
        menu.DropDownItems.Add(Item("打開腳本資料夾", OpenScriptsFolder));
        menu.DropDownItems.Add(Item("開啟 flows.json", () =>
        {
            if (!File.Exists(FlowsFile)) SaveFlows();
            OpenPath(FlowsFile);
        }));
        menu.DropDownItems.Add(Item("重新讀取 flows.json", () => { LoadFlows(); ShowBalloon("流程", $"讀到 {_flows.Count} 個流程。"); }));
    }

    private string FlowMenuLine(FlowDefinition f, FlowRun? run)
    {
        var mark = run is { Running: true } ? "▶ " : run is { WaitingConfirm: true } ? "⚠ " : !f.Enabled ? "⏸ " : StateOf(f).Finished ? "✓ " : "";
        return $"{mark}{f.Name}　— {FlowSchedule.Describe(f.Trigger, FlowName)}";
    }

    private string? FlowName(string id) => _flows.FirstOrDefault(x => x.Id == id)?.Name;

    private string FlowStatusLine(FlowDefinition f, FlowRun? run)
    {
        var s = StateOf(f);
        if (run is { Running: true }) return $"執行中：{run.StepName}";
        var parts = new List<string>();
        if (!f.Enabled) parts.Add("已停用");
        else if (s.Finished) parts.Add("已經成功過，不再自動開始（重設可以再來一次）");
        else if (run is { WaitingConfirm: true }) parts.Add("等你確認有風險的步驟");
        else if (FlowSchedule.Next(f.Trigger, s, DateTime.Now, _flowsStarted) is { } next)
            parts.Add($"下次 {(next.Date == DateTime.Today ? next.ToString("HH:mm") : next.ToString("M/d HH:mm"))}");
        else if (f.Trigger.Kind == FlowTriggerKind.Folder && _folderWatches.TryGetValue(f.Id, out var w) && w.Error != null)
            parts.Add(w.Error);
        parts.Add(s.LastRun is { } last ? $"上次 {last:M/d HH:mm}：{s.LastSummary ?? "（沒有結果）"}" : "還沒執行過");
        if (s.Runs > 0) parts.Add($"成功 {s.Runs} 次");
        return string.Join("　", parts);
    }

    private List<(string? Id, string Name)> FlowPetChoices()
        => _pets.Where(h => !h.Temporary).Select(h => (h.Pet.Def.Id, h.Pet.Def.Name)).Distinct()
            .Select(x => ((string?)x.Id, x.Name)).ToList();

    private void EditFlow(FlowDefinition? current, FlowDefinition? template = null)
    {
        var draft = current?.Clone() ?? template ?? new FlowDefinition();
        using var dlg = new FlowDialog(draft, _flows, FlowPetChoices(), current == null);
        if (dlg.ShowDialog(DialogOwner) != DialogResult.OK) return;
        var f = dlg.Result;
        if (current == null)
        {
            _flows.Add(f);
            StateOf(f);
        }
        else
        {
            int i = _flows.IndexOf(current);
            if (i < 0) return;
            // 盯的資料夾或條件換了：舊的基準沒有意義，當作第一次
            if (FolderConfig(current.Trigger) != FolderConfig(f.Trigger) || current.Trigger.Kind != f.Trigger.Kind)
                StateOf(f).Signature = null;
            _flows[i] = f;
            if (_flowRuns.GetValueOrDefault(f.Id) is { } run) run.WaitingConfirm = false;
        }
        _flowDue.Remove(f.Id);
        SaveFlows();
        _flowManager?.RefreshList();
        if (dlg.RunNow) RunNow(f, null);
        else if (f.Trigger.Kind == FlowTriggerKind.Startup && f.Enabled && current == null)
            ShowBalloon("流程", $"「{f.Name}」下次開啟 DesktopPet 時會開始。");
    }

    private void ResetFlow(FlowDefinition f)
    {
        var text = $"重設「{f.Name}」：成功次數歸零（{{run}} 從 1 開始）、「成功之後就停」可以再來一次";
        if (f.Trigger.Kind == FlowTriggerKind.Folder) text += "，資料夾裡現有的檔案也會當作新的（下次掃描時就會開始）";
        if (AskTopmost(text + "。\n\n確定要重設嗎？", "重設流程", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        StateOf(f).Reset();
        if (_flowRuns.GetValueOrDefault(f.Id) is { } run) run.WaitingConfirm = false;
        if (_folderWatches.Remove(f.Id, out var w)) w.Dispose();
        SaveFlowState();
    }

    private void DeleteFlow(FlowDefinition f)
    {
        var followers = _flows.Where(x => x.Trigger.Kind == FlowTriggerKind.AfterFlow && x.Trigger.AfterFlow == f.Id).Select(x => $"「{x.Name}」").ToList();
        var text = $"刪除流程「{f.Name}」？（你的腳本和檔案不會被動到）";
        if (followers.Count > 0) text += $"\n\n{string.Join("、", followers)}接在它後面，刪除之後就不會再開始。";
        if (AskTopmost(text, "刪除流程", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        StopFlow(f);
        _flows.Remove(f);
        _flowDue.Remove(f.Id);
        _flowRuns.Remove(f.Id);
        _jobs.Remove(FlowKey(f));
        SaveFlows();
    }

    private void ExportFlows(IEnumerable<FlowDefinition> flows)
    {
        var list = flows.ToList();
        using var dlg = new SaveFileDialog
        {
            Title = "匯出流程",
            Filter = "流程（*.json）|*.json",
            FileName = list.Count == 1 ? SafeFileName(list[0].Name) + ".flow.json" : "flows.json",
        };
        if (dlg.ShowDialog(DialogOwner) != DialogResult.OK) return;
        try { File.WriteAllText(dlg.FileName, FlowStore.Serialize(list), Encoding.UTF8); }
        catch (Exception ex) { AskTopmost("沒辦法匯出：" + ex.Message, "匯出流程", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "flow" : s;
    }

    /// <summary>匯入的流程先停用：裡面的指令會在你的電腦上執行，看過再啟用。</summary>
    private void ImportFlows()
    {
        using var dlg = new OpenFileDialog { Title = "匯入流程", Filter = "流程（*.json）|*.json|所有檔案|*.*", CheckFileExists = true };
        if (dlg.ShowDialog(DialogOwner) != DialogResult.OK) return;
        List<FlowDefinition> imported;
        try { imported = FlowStore.Import(File.ReadAllText(dlg.FileName), _flows.Select(f => f.Id)); }
        catch (Exception ex)
        {
            AskTopmost("看不懂這個檔案：" + ex.Message, "匯入流程", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (imported.Count == 0)
        {
            AskTopmost("檔案裡沒有流程。", "匯入流程", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var all = _flows.Concat(imported).ToList();
        var sb = new StringBuilder();
        foreach (var f in imported)
        {
            f.Enabled = false;
            sb.Append($"・{f.Name}（{FlowSchedule.Describe(f.Trigger, id => all.FirstOrDefault(x => x.Id == id)?.Name)}，{f.Steps.Count} 個步驟）\n");
            foreach (var s in f.Steps.Select((s, i) => $"    {i + 1}. {s.DisplayName(i)}：{s.Command}")) sb.Append(s).Append('\n');
            foreach (var p in FlowStore.Problems(f, all)) sb.Append("    ⚠ ").Append(p).Append('\n');
        }
        if (AskTopmost($"要匯入這些流程嗎？\n\n{sb}\n匯入之後先停用：裡面的指令會在這台電腦上執行，請確認過指令、資料夾，再到「流程」選單裡啟用。",
                "匯入流程", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        foreach (var f in imported)
        {
            _flows.Add(f);
            StateOf(f);
        }
        SaveFlows();
    }

    private void OpenFlowLog()
    {
        var file = FlowLogFile(DateTime.Now);
        if (File.Exists(file)) OpenPath(file);
        else
        {
            Directory.CreateDirectory(AppPaths.LocalData);
            OpenPath(AppPaths.LocalData);
        }
    }

    // ───────── 舊的「幫我跑指令」 ─────────

    /// <summary>舊版存在寵物身上的指令轉成一步的流程（交給同一種寵物），之後就從流程管理。</summary>
    private void MigrateCommands()
    {
        if (_flowsError != null) return; // flows.json 讀不出來：先不要動
        var moved = new List<string>();
        foreach (var e in _settings.Pets)
        {
            if (e.Command is not { } c) continue;
            if (!string.IsNullOrWhiteSpace(c.Command))
            {
                var f = FlowStore.FromLegacyCommand(c.Command, c.Folder, c.RepeatMinutes, c.TimeoutMinutes, c.AutoStart, c.Notify, e.Id);
                _flows.Add(f);
                StateOf(f);
                moved.Add(f.Name);
            }
            e.Command = null;
        }
        if (moved.Count == 0) return;
        SaveFlows();
        _settings.Save();
        Log.Info($"「幫我跑指令」轉成流程：{string.Join("、", moved)}");
        ShowBalloon("指令搬到「流程」了", $"{string.Join("、", moved.Take(3))}{(moved.Count > 3 ? "…" : "")}\n系統匣 →「流程」→「管理流程…」可以修改、交給別隻寵物。");
    }

    // ───────── 執行：手動、交給某隻寵物 ─────────

    private static string RunLabel(FlowDefinition f)
        => f.Trigger.Kind == FlowTriggerKind.Files ? "選檔案執行…"
            : "現在執行" + (FlowRunner.RiskySteps(f).Count > 0 ? "（會先確認）" : "");

    /// <summary>你叫的：處理檔案的流程先選檔案；有風險的步驟會先問你。<paramref name="by"/> = 交給這隻寵物。</summary>
    private void RunNow(FlowDefinition f, PetHost? by)
    {
        if (f.Trigger.Kind == FlowTriggerKind.Files)
        {
            using var dlg = new OpenFileDialog { Title = $"選擇要交給「{f.Name}」的檔案", Multiselect = true, CheckFileExists = true };
            if (dlg.ShowDialog(DialogOwner) != DialogResult.OK || dlg.FileNames.Length == 0) return;
            StartFlow(f, new FlowStart("files", null, Matching(f, dlg.FileNames)), manual: true, by);
            return;
        }
        RunFlow(f, "manual", manual: true, by: by);
    }

    private static List<string> Matching(FlowDefinition f, IEnumerable<string> files)
        => files.Where(x => FolderSignature.Matches(Path.GetFileName(x.TrimEnd('\\', '/')), f.Trigger.Pattern)).ToList();

    private void ToggleFlow(FlowDefinition f)
    {
        f.Enabled = !f.Enabled;
        if (!f.Enabled) _flowDue.Remove(f.Id);
        SaveFlows();
    }

    private void DuplicateFlow(FlowDefinition f)
    {
        var copy = f.Clone();
        copy.Id = FlowDefinition.NewId();
        copy.Name = f.Name + "（複本）";
        copy.Enabled = false; // 複本先停用：改好再啟用，不會和原本的一起跑
        _flows.Insert(_flows.IndexOf(f) + 1, copy);
        StateOf(copy);
        SaveFlows();
    }

    /// <summary>寵物右鍵「工作」→「交給我做」：任何流程、腳本資料夾裡的腳本，都可以叫這一隻現在做。</summary>
    private ToolStripMenuItem GiveWorkMenu(PetHost h)
    {
        var menu = new ToolStripMenuItem("交給我做");
        menu.DropDownItems.Add(new ToolStripMenuItem("…"));
        menu.DropDownOpening += (_, _) =>
        {
            menu.DropDownItems.Clear();
            void Add(FlowDefinition f, string? status = null)
            {
                var run = _flowRuns.GetValueOrDefault(f.Id);
                if (run is { Running: true })
                    menu.DropDownItems.Add(new ToolStripMenuItem($"▶ {f.Name}（{run.By?.Pet.Def.Name ?? "別隻"}正在做）") { Enabled = false });
                else
                {
                    var mi = Item(f.Name + (f.Trigger.Kind == FlowTriggerKind.Files ? "（選檔案）…" : FlowRunner.RiskySteps(f).Count > 0 ? "（會先確認）" : ""), () => RunNow(f, h));
                    mi.ToolTipText = status;
                    menu.DropDownItems.Add(mi);
                }
            }
            // 住在資料夾裡：這個資料夾的流程排在最前面（狀態寫在提示裡）
            var home = h.Pet.IsResident ? h.Entry.Home : null;
            var mine = home != null ? _flows.Where(f => FlowFolders.IsAbout(f, home)).ToList() : new List<FlowDefinition>();
            if (home != null)
            {
                menu.DropDownItems.Add(new ToolStripMenuItem($"「{FolderName(home)}」的流程") { Enabled = false });
                foreach (var f in mine) Add(f, FlowStatusLine(f, _flowRuns.GetValueOrDefault(f.Id)));
                if (mine.Count == 0)
                    menu.DropDownItems.Add(new ToolStripMenuItem("（還沒有：盯著這個資料夾、或在這裡執行的流程）") { Enabled = false });
                menu.DropDownItems.Add(Item($"新增「{FolderName(home)}」的流程…", () => EditFlow(null, new FlowDefinition
                {
                    Name = $"「{FolderName(home)}」有變化時",
                    Pet = h.Pet.Def.Id,
                    Trigger = new FlowTrigger { Kind = FlowTriggerKind.Folder, Folder = home },
                })));
                menu.DropDownItems.Add(new ToolStripSeparator());
            }
            var others = _flows.Except(mine).ToList();
            foreach (var f in others) Add(f);
            if (others.Count > 0) menu.DropDownItems.Add(new ToolStripSeparator());
            AddScriptItems(menu.DropDownItems, e => RunScript(e, h, null));
            menu.DropDownItems.Add(new ToolStripSeparator());
            if (home == null) menu.DropDownItems.Add(Item("新增流程…", () => EditFlow(null, new FlowDefinition { Pet = h.Pet.Def.Id })));
            menu.DropDownItems.Add(Item("管理流程…", ShowFlowManager));
        };
        return menu;
    }

    /// <summary>
    /// 這個流程的管家：住在它的資料夾裡的寵物（盯著那個資料夾、或步驟在那裡執行）。
    /// 資料夾沒開著時牠在裡面睡覺，要叫你時才出來（<see cref="UpdatePresence"/>）。
    /// </summary>
    private PetHost? KeeperOf(FlowDefinition f)
        => _pets.FirstOrDefault(h => h.Pet.IsResident && !h.Temporary && !_leaving.ContainsKey(h) && FlowFolders.IsAbout(f, h.Entry.Home));

    /// <summary>負責這個流程的寵物：正在做的那隻 → 管家 → 指定的那種寵物（還沒有人做、也沒有指定 = null）。</summary>
    private PetHost? PetOfFlow(FlowDefinition f)
    {
        if (_flowRuns.GetValueOrDefault(f.Id) is { Running: true, By: { } by } && _pets.Contains(by)) return by;
        if (KeeperOf(f) is { } keeper) return keeper;
        return f.Pet is { } id ? _pets.FirstOrDefault(h => h.Pet.Def.Id == id && !h.Temporary) : null;
    }

    /// <summary>管理流程視窗的「交給」欄。</summary>
    private string FlowPetLabel(FlowDefinition f)
    {
        if (KeeperOf(f) is { } keeper) return keeper.Pet.Def.Name + (keeper.Away ? "（在資料夾裡）" : "（管家）");
        return f.Pet is { } id ? _library.Get(id)?.Name ?? id : "有空的寵物";
    }

    // ───────── 腳本資料夾 ─────────

    private string ScriptsFolder => string.IsNullOrWhiteSpace(_settings.Jobs.ScriptsFolder)
        ? Path.Combine(AppPaths.RoamingData, "scripts")
        : Environment.ExpandEnvironmentVariables(_settings.Jobs.ScriptsFolder);

    /// <summary>腳本資料夾的腳本加進選單（子資料夾變成子選單）。</summary>
    private void AddScriptItems(ToolStripItemCollection items, Action<ScriptEntry> onPick)
    {
        var scripts = ScriptLibrary.List(ScriptsFolder);
        if (scripts.Count == 0)
            items.Add(new ToolStripMenuItem("（腳本資料夾是空的）") { Enabled = false });
        var top = new ToolStripMenuItem("腳本");
        foreach (var group in scripts.GroupBy(e => e.Group))
        {
            var target = group.Key.Length == 0 ? top.DropDownItems : ((ToolStripMenuItem)top.DropDownItems.Add(group.Key)).DropDownItems;
            foreach (var entry in group)
            {
                var e = entry;
                target.Add(Item(e.Name, () => onPick(e)));
            }
        }
        if (top.DropDownItems.Count > 0) items.Add(top);
        items.Add(Item("打開腳本資料夾", OpenScriptsFolder));
    }

    /// <summary>腳本資料夾裡的腳本：臨時的一步流程，交給這一隻（有檔案的話接在指令後面 = {files}）。</summary>
    private void RunScript(ScriptEntry e, PetHost? by, IReadOnlyList<string>? files)
    {
        if (ScriptLibrary.FlowFor(e.Path, files is { Count: > 0 } ? "{files}" : null) is not { } f) return;
        if (_scriptFlows.TryGetValue(f.Id, out var existing) && _flowRuns.GetValueOrDefault(f.Id) is { Running: true })
        {
            ShowBalloon(existing.Name, "這個腳本還在跑。");
            return;
        }
        _scriptFlows[f.Id] = f;
        StartFlow(f, new FlowStart(files is { Count: > 0 } ? "files" : "manual", null, files), manual: true, by);
    }

    private void OpenScriptsFolder()
    {
        var dir = ScriptsFolder;
        try
        {
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "說明.txt"),
                    "把你的腳本（.bat、.cmd、.ps1、.py、.js、.vbs、.exe）放在這裡：\r\n"
                    + "・右鍵寵物 →「工作」→「交給我做」→「腳本」就能叫牠跑，結果寵物會告訴你。\r\n"
                    + "・把檔案拖給寵物 →「交給腳本」：檔案的路徑會接在指令後面（每個都加了引號）。\r\n"
                    + "・可以用子資料夾分類；底線（_）開頭的檔案和資料夾不會列出來（放共用的模組）。\r\n"
                    + "・腳本印出 ::pet progress 40、::pet needs-you 請確認 之類的一行，就能跟寵物說話。\r\n"
                    + "・要定時、資料夾有變化就跑、串接好幾個腳本：系統匣 →「流程」→「管理流程…」。\r\n"
                    + "・想用別的資料夾（例如你原本集中管理腳本的地方）：「管理流程…」→「腳本資料夾…」。\r\n",
                    new UTF8Encoding(true));
            }
            OpenPath(dir);
        }
        catch (Exception ex)
        {
            AskTopmost($"沒辦法打開腳本資料夾：{dir}\n{ex.Message}", "腳本資料夾", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ChooseScriptsFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "腳本資料夾（放 .bat、.ps1、.py… 的地方）", UseDescriptionForTitle = true };
        if (Directory.Exists(ScriptsFolder)) dlg.SelectedPath = ScriptsFolder;
        if (dlg.ShowDialog(DialogOwner) != DialogResult.OK) return;
        _settings.Jobs.ScriptsFolder = dlg.SelectedPath;
        _settings.Save();
        _flowManager?.RefreshList();
    }

    // ───────── 把檔案拖給寵物 ─────────

    /// <summary>
    /// 檔案拖到寵物身上：寵物不搬、不改檔案，只問你要交給哪個流程或腳本（檔案的路徑變成 {file}、{files}、{files_list}）。
    /// </summary>
    private void GiveFiles(PetHost host, string[] files)
    {
        host.Pet.React("catch", null, "happy");
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        var names = files.Length == 1 ? $"「{Path.GetFileName(files[0].TrimEnd('\\', '/'))}」" : $" {files.Length} 個檔案";
        menu.Items.Add(new ToolStripMenuItem($"把{names}交給{host.Pet.Def.Name}…") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        int offered = 0;
        foreach (var flow in _flows.Where(x => x.Trigger.Kind == FlowTriggerKind.Files))
        {
            var f = flow;
            var match = Matching(f, files);
            if (match.Count == 0) continue;
            offered++;
            var text = f.Name + (match.Count < files.Length ? $"（{match.Count} 個符合）" : "");
            if (_flowRuns.GetValueOrDefault(f.Id) is { Running: true })
                menu.Items.Add(new ToolStripMenuItem(text + "　— 還在跑") { Enabled = false });
            else
                menu.Items.Add(Item(text, () => StartFlow(f, new FlowStart("files", null, match), manual: true, host)));
        }
        if (offered == 0)
            menu.Items.Add(new ToolStripMenuItem("（還沒有處理這種檔案的流程）") { Enabled = false });
        var scripts = new ToolStripMenuItem("交給腳本");
        AddScriptItems(scripts.DropDownItems, e => RunScript(e, host, files));
        menu.Items.Add(scripts);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("新增處理檔案的流程…", () => EditFlow(null, new FlowDefinition
        {
            Pet = host.Pet.Def.Id,
            Trigger = new FlowTrigger { Kind = FlowTriggerKind.Files, Pattern = PatternOf(files) },
        })));
        menu.Items.Add(Item("複製路徑", () =>
        {
            try { Clipboard.SetText(string.Join(Environment.NewLine, files)); }
            catch (Exception ex) { Log.Error("複製到剪貼簿", ex); }
        }));
        menu.Closed += (_, _) => _ui.Post(_ => menu.Dispose(), null);
        Native.SetForegroundWindow(host.Window.Handle);
        menu.Show(Control.MousePosition);
    }

    /// <summary>新增流程時預先填好的檔案條件：拖過來的檔案的副檔名（"*.pdf;*.xlsx"）。</summary>
    private static string? PatternOf(IEnumerable<string> files)
    {
        var exts = files.Select(f => Path.GetExtension(f).ToLowerInvariant()).Where(e => e.Length > 1).Distinct().Take(5).ToList();
        return exts.Count == 0 ? null : string.Join(";", exts.Select(e => "*" + e));
    }

    // ───────── 管理流程的視窗 ─────────

    private FlowManagerWindow? _flowManager;

    private void ShowFlowManager()
    {
        if (_flowManager is { IsDisposed: false })
        {
            _flowManager.Activate();
            return;
        }
        var w = new FlowManagerWindow(new FlowManagerWindow.Actions
        {
            Flows = () => _flows,
            Line = f => (FlowSchedule.Describe(f.Trigger, FlowName),
                FlowPetLabel(f),
                FlowStatusLine(f, _flowRuns.GetValueOrDefault(f.Id)),
                _flowRuns.GetValueOrDefault(f.Id) is { Running: true }),
            Add = () => EditFlow(null),
            Edit = f => EditFlow(f),
            Duplicate = DuplicateFlow,
            Delete = DeleteFlow,
            Toggle = ToggleFlow,
            Run = f =>
            {
                if (_flowRuns.GetValueOrDefault(f.Id) is { Running: true }) StopFlow(f);
                else RunNow(f, null);
            },
            Reset = ResetFlow,
            Export = list => ExportFlows(list),
            Import = ImportFlows,
            OpenLog = OpenFlowLog,
            OpenScripts = OpenScriptsFolder,
            ChooseScripts = ChooseScriptsFolder,
            ScriptsFolder = () => ScriptsFolder,
            HasPet = f => PetOfFlow(f) != null,
            FindPet = f => { if (PetOfFlow(f) is { } h) ShowPet(h); },
        });
        w.FormClosed += (_, _) => { if (_flowManager == w) _flowManager = null; };
        _flowManager = w;
        w.TopMost = _settings.AlwaysOnTop;
        w.Show();
        Native.SetForegroundWindow(w.Handle);
    }

    private IEnumerable<string> FlowDebugLines()
    {
        if (_flows.Count == 0) yield break;
        yield return $"流程 {_flows.Count}（啟用 {_flows.Count(f => f.Enabled)}）　盯資料夾 {_folderWatches.Count}";
        foreach (var f in _flows.Take(6))
        {
            var run = _flowRuns.GetValueOrDefault(f.Id);
            var w = _folderWatches.GetValueOrDefault(f.Id);
            yield return $"  {FlowMenuLine(f, run)}" + (w != null ? $"　通知 {(w.Watcher != null ? "有" : "無")} 掃描 {(w.Scanning ? "中" : w.NextScan.ToString("HH:mm:ss"))}{(w.Change.Candidate != null ? " 確認中" : "")}" : "");
        }
    }
}

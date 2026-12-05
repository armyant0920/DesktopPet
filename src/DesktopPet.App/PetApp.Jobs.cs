using System.Text;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.App;

/// <summary>
/// 寵物替你做的工作：每隻寵物同時負責一份工作，用肢體語言回報（專心做事、跳起來叫你、開心地抱著結果）。
/// <list type="bullet">
/// <item>Claude Code 的 session（hooks → <c>DesktopPet.exe signal claude-code</c> → 本機回報）</item>
/// <item>claude.ai 的對話、盯網頁上的東西、下載（瀏覽器擴充功能 → 本機回報，實驗中）</item>
/// <item>其他程式的回報（<c>DesktopPet.exe signal --job … --state …</c> 或 POST /v1/signal）</item>
/// <item>寵物替你跑的指令（腳本可以用 <c>::pet</c> 開頭的一行跟寵物說話）、計時與番茄鐘</item>
/// </list>
/// 誰負責哪份工作由 <see cref="JobBoard"/> 決定；這裡負責回報伺服器、頭上的對話框、小卡、選單、指令與計時。
/// </summary>
internal sealed partial class PetApp
{
    private readonly JobBoard _jobs = new();
    private JobRouter? _router;
    private SignalServer? _server;
    private string? _serverError;
    private System.Windows.Forms.Timer? _jobTimer;
    private JobCard? _card;
    private readonly Dictionary<int, JobBubble> _bubbles = new();
    /// <summary>工作的一句話上次改變的時間（用來在進行中時短暫顯示對話框）。</summary>
    private readonly Dictionary<int, (string? Text, JobState State, double At)> _bubbleNews = new();
    private readonly Dictionary<int, CommandRun> _commands = new();
    private readonly Dictionary<int, TimerRun> _timers = new();
    /// <summary>沒事做、正在離開的小幫手（什麼時候移除）。</summary>
    private readonly Dictionary<PetHost, double> _leaving = new();
    private readonly Dictionary<string, JobState> _loggedState = new();

    private sealed class CommandRun
    {
        public CancellationTokenSource? Cts;
        public bool Running;
        public string? LastHash;
        public DateTime? NextRun;
        public DateTime FinishedAt;
        /// <summary>最新一行輸出（背景執行緒寫入）與上次顯示的那一行。</summary>
        public volatile string? Latest;
        public string? Shown;
        /// <summary>腳本對寵物說的話（<c>::pet …</c>），還沒套用的部分（背景執行緒合併，UI 執行緒套用）。</summary>
        public PetMarker? Marker;
        /// <summary>腳本自己在說話（用過 ::pet text 之類）：一般的輸出就不再顯示在頭上。</summary>
        public volatile bool Talks;
        /// <summary>腳本取的標題（::pet title）。</summary>
        public string? Title;
    }

    private sealed class TimerRun
    {
        public required Countdown Countdown;
        public JobState? Applied;
    }

    private static string CommandKey(PetHost h) => "cmd:" + h.WorkerKey;
    private static string TimerKey(PetHost h) => "timer:" + h.WorkerKey;

    // ───────── 開始／結束 ─────────

    private void StartJobs()
    {
        _jobs.Changed += OnJobChanged;
        _jobs.WorkerWanted += OnWorkerWanted;
        // 指定給某種寵物的盯哨：住在資料夾裡、資料夾沒開的，還有正在離開的小幫手不算
        _jobs.PetOf = key => HostOf(key) is { Away: false } h && !_leaving.ContainsKey(h) ? h.Pet.Def.Id : null;
        _router = new JobRouter(s => _ui.Post(_ => { if (!_disposed) _jobs.Apply(s); }, null));
        if (_settings.Jobs.Enabled) StartServer();
        _jobTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _jobTimer.Tick += (_, _) =>
        {
            try { JobTick(); }
            catch (Exception ex) { Log.Error("工作計時", ex); }
            try { FlowTick(); }
            catch (Exception ex) { Log.Error("流程", ex); }
        };
        _jobTimer.Start();
        // 設定好要重複的指令：一個間隔之後開始跑（有風險的指令不會自動跑）
        // 開機自動開始的（一直盯著的腳本）過幾秒就開始；設定了重複的，一個間隔之後繼續跑
        int stagger = 0;
        foreach (var h in _pets)
        {
            if (h.Entry.Command is not { } c || CommandSafety.Risks(c.Command).Count > 0) continue;
            if (c.AutoStart) CommandState(h).NextRun = DateTime.Now.AddSeconds(5 + 2 * stagger++);
            else if (c.RepeatMinutes > 0) CommandState(h).NextRun = DateTime.Now.AddMinutes(c.RepeatMinutes);
        }
        StartFlows();
    }

    private void StartServer()
    {
        if (_server != null) return;
        int port = _settings.Jobs.Port;
        try
        {
            var server = new SignalServer(port, r => _router!.Handle(r));
            server.Start();
            _server = server;
            _serverError = null;
            Log.Info($"工作回報：在 127.0.0.1:{port} 等待 Claude Code、擴充功能、其他程式的回報");
        }
        catch (Exception ex)
        {
            _serverError = ex.Message;
            Log.Warn($"工作回報沒辦法啟動（127.0.0.1:{port}）：{ex.Message}");
            ShowBalloon("工作回報沒辦法啟動", $"連接埠 {port} 可能被其他程式（或另一個 DesktopPet）佔用了。可以在 settings.json 的 jobs.port 換一個。", ToolTipIcon.Warning);
        }
    }

    private void StopServer()
    {
        _server?.Dispose();
        _server = null;
    }

    private void ShutdownJobs()
    {
        _jobTimer?.Stop();
        _jobTimer?.Dispose();
        StopServer();
        ShutdownFlows();
        foreach (var c in _commands.Values) c.Cts?.Cancel();
        foreach (var b in _bubbles.Values) b.Dispose();
        _bubbles.Clear();
        _card?.Dispose();
    }

    /// <summary>新的寵物：放上工作看板。</summary>
    private void RegisterWorker(PetHost h)
    {
        h.Clicked = OnPetClicked;
        _jobs.AddWorker(h.WorkerKey, AcceptsAgents(h), h.Temporary);
    }

    /// <summary>寵物離開：牠的工作交給別隻（指令停止、計時取消）。</summary>
    private void UnregisterWorker(PetHost h)
    {
        if (_commands.Remove(h.WorkerKey, out var c)) c.Cts?.Cancel();
        _jobs.Remove(CommandKey(h));
        if (_timers.Remove(h.WorkerKey)) _jobs.Remove(TimerKey(h));
        _jobs.RemoveWorker(h.WorkerKey);
        if (_bubbles.Remove(h.WorkerKey, out var b)) b.Dispose();
        _bubbleNews.Remove(h.WorkerKey);
        _leaving.Remove(h);
    }

    private bool AcceptsAgents(PetHost h) => (h.Entry.AcceptsAgents ?? true) && !h.Away && !_leaving.ContainsKey(h);

    // ───────── 每一格／每秒 ─────────

    /// <summary>每一格：把負責的工作的狀態告訴寵物（寵物自己決定怎麼表現）。</summary>
    private void SyncWork(PetHost h)
    {
        _jobs.SetAcceptsAgents(h.WorkerKey, AcceptsAgents(h));
        var job = _jobs.JobOf(h.WorkerKey);
        // 工作中站到工作的視窗上（先設定視窗，SetWork 開始工作時才會先過去）
        h.Pet.SetWorkWindow(h.WorkHandle);
        // 安靜的工作（例如設成安靜的盯哨）：只顯示對話框，寵物照常活動，不跳起來叫你
        if (job is { Ended: false, Quiet: true, Pending: true }) h.Pet.SetWork(null, true);
        else if (job is { Ended: false }) h.Pet.SetWork(job.State, job.Seen);
        else h.Pet.SetWork(null, true);
    }

    private void JobTick()
    {
        var now = DateTime.Now;
        double t = _clock.Elapsed.TotalSeconds;
        _jobs.Tick();
        // 擴充功能讓你挑「交給哪一隻」：只列自己的寵物（不列臨時小幫手）
        _router?.SetPets(_pets.Where(h => !h.Temporary).Select(h => new PetChoice(h.Pet.Def.Id, h.Pet.Def.Name)));

        foreach (var h in _pets.ToList())
        {
            if (_timers.TryGetValue(h.WorkerKey, out var run)) ApplyTimer(h, run);
            _commands.TryGetValue(h.WorkerKey, out var cmd);
            if (cmd is { Running: true }) ApplyMarkers(h, cmd);
            if (cmd is { Running: true, Talks: false } && cmd.Latest is { } line && !ReferenceEquals(line, cmd.Shown))
            {
                cmd.Shown = line;
                _jobs.Apply(new JobSignal(CommandKey(h), JobKind.Command, null) { Text = ClaudeHooks.FirstLine(line, 60) }, h.WorkerKey);
            }
            else if (cmd is { Running: false })
            {
                if (cmd.NextRun is { } due && now >= due) RunCommand(h, scheduled: true);
                // 只跑一次的指令：看過結果一陣子之後收掉，寵物可以接別的工作
                else if (h.Entry.Command is not { RepeatMinutes: > 0 } && _jobs.Get(CommandKey(h)) is { Pending: false } j
                         && now - cmd.FinishedAt > TimeSpan.FromMinutes(5))
                    _jobs.Remove(j.Key);
            }
        }

        // 小幫手：沒事做一分鐘就離開
        foreach (var h in _pets.Where(p => p.Temporary).ToList())
        {
            if (_leaving.TryGetValue(h, out var gone))
            {
                if (t >= gone) RemovePet(h);
                continue;
            }
            var job = _jobs.JobOf(h.WorkerKey);
            var w = _jobs.Worker(h.WorkerKey);
            if ((job == null || job.Ended) && w != null && now - w.FreeSince > TimeSpan.FromMinutes(1) && !h.IsDragging)
            {
                _leaving[h] = t + 1.5;
                _jobs.SetAcceptsAgents(h.WorkerKey, false);
                if (!h.Pet.React("leave", "sparkle", "teleport_out")) _leaving[h] = t;
            }
        }
    }

    // ───────── 看板的事件 ─────────

    private void OnJobChanged(Job job)
    {
        if (!_loggedState.TryGetValue(job.Key, out var last) || last != job.State)
        {
            _loggedState[job.Key] = job.State;
            Log.Info($"工作 {job}" + (job.Worker is { } w ? $"（{HostOf(w)?.Pet.Def.Name ?? "?"}）" : "（沒有寵物負責）"));
        }
        if (_jobs.Get(job.Key) == null) _loggedState.Remove(job.Key);
        if (_card is { Visible: true } card && card.JobKey == job.Key)
        {
            if (_jobs.Get(job.Key) == null) card.Hide();
            else RefreshCard(job, near: null);
        }
    }

    /// <summary>沒有空的寵物：等這一輪分配結束再叫小幫手（不要在看板分配到一半的時候加寵物）。</summary>
    private void OnWorkerWanted(Job job) => _ui.Post(_ => { if (!_disposed) SpawnHelper(job); }, null);

    private void SpawnHelper(Job job)
    {
        if (job.Worker != null || job.Ended || _jobs.Get(job.Key) != job) return; // 等的時候已經有寵物接手了
        int max = Math.Clamp(_settings.Jobs.MaxHelpers, 0, 6);
        if (!_settings.Jobs.Helpers || _pets.Count(p => p.Temporary && !_leaving.ContainsKey(p)) >= max || !_shown) return;
        var onScreen = _pets.Select(p => p.Pet.Def.Id).ToHashSet();
        var choices = _library.Playable.Where(d => !onScreen.Contains(d.Id)).ToList();
        if (choices.Count == 0) choices = _library.Playable.ToList();
        if (choices.Count == 0) return;
        var def = choices[_seed.Next(choices.Count)];
        var c = CursorPos();
        var host = AddHost(def, new AppSettings.PetEntry { Id = def.Id }, c.X, temporary: true);
        DropAt(host, new Vec2(c.X + (_seed.NextDouble() - 0.5) * 300, _world.ScreenAt(c.X, c.Y)?.WorkArea.Top + 40 ?? c.Y - 200));
        host.Pet.SpawnFx("sparkle");
        Log.Info($"沒有空的寵物，叫了小幫手{def.Name}來接「{job.Title}」");
        RebuildPetMenus();
    }

    private PetHost? HostOf(int worker) => _pets.FirstOrDefault(h => h.WorkerKey == worker);

    // ───────── 點寵物、切過去 ─────────

    /// <summary>點寵物：手上的工作在等你 → 知道了，並切到那個視窗（沒有視窗就打開小卡）。</summary>
    private bool OnPetClicked(PetHost h)
    {
        var job = _jobs.JobOf(h.WorkerKey);
        if (job is not { Ended: false, Pending: true }) return false;
        if (job.Kind == JobKind.Timer)
        {
            TimerNext(h);
            h.Pet.React("ack", null, "happy");
            return true;
        }
        _jobs.Acknowledge(job.Key);
        h.Pet.React("ack", null, "happy");
        // 已經在那個視窗了（例如一直看著終端機）：切過去沒有意義，打開小卡看內容
        if (AlreadyThere(job) || !GoTo(job)) ShowCard(h);
        return true;
    }

    /// <summary>工作的視窗就是現在的前景視窗。</summary>
    private static bool AlreadyThere(Job job)
    {
        if (job.Window == 0) return false;
        var fg = Native.GetForegroundWindow();
        return fg != IntPtr.Zero && (fg.ToInt64() == job.Window || Native.GetAncestor(new IntPtr(job.Window), Native.GA_ROOT) == fg);
    }

    private static bool CanGoTo(Job job)
        => job.Kind is (JobKind.Web or JobKind.Watch) && !job.Ended || job.Window != 0 && Native.IsWindow(new IntPtr(job.Window));

    /// <summary>切到工作所在的視窗（終端機、VS Code、瀏覽器分頁）。</summary>
    private bool GoTo(Job job)
    {
        if (job.Window != 0)
        {
            var hwnd = new IntPtr(job.Window);
            if (Native.IsWindow(hwnd))
            {
                if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
                Native.SetForegroundWindow(hwnd);
                return true;
            }
        }
        if (job.Kind is (JobKind.Web or JobKind.Watch) && !job.Ended && _router != null)
        {
            // 由擴充功能切到那個分頁（幾秒內）；下載的話打開所在的資料夾
            _router.RequestWebFocus(job.Key);
            return true;
        }
        return false;
    }

    // ───────── 頭上的對話框 ─────────

    private void UpdateBubble(PetHost h, double now, Vec2 cursor)
    {
        var job = _jobs.JobOf(h.WorkerKey);
        _bubbles.TryGetValue(h.WorkerKey, out var bubble);
        if (job is not { Ended: false } || !_shown || h.Away || h.IsDragging || h.Pet.InTheWay)
        {
            if (bubble is { Visible: true }) bubble.Hide();
            return;
        }
        var pet = h.Pet;
        var body = pet.BodyRect;
        bool hover = body.Inflate(6 * pet.Scale, 10 * pet.Scale).Contains(cursor.X, cursor.Y)
            || bubble is { Visible: true } && bubble.Bounds.Contains((int)cursor.X, (int)cursor.Y);

        // 一句話變了（或狀態變了）：進行中也短暫顯示
        if (!_bubbleNews.TryGetValue(h.WorkerKey, out var news) || news.Text != job.Text || news.State != job.State)
            _bubbleNews[h.WorkerKey] = news = (job.Text, job.State, now);
        bool fresh = now - news.At < 5 && job.State == JobState.Working && _settings.Jobs.ShowWorkingText;

        bool show = job.Pending || hover || fresh && !_settings.FocusMode;
        if (!show)
        {
            if (bubble is { Visible: true }) bubble.Hide();
            return;
        }
        if (bubble == null)
        {
            bubble = new JobBubble();
            var host = h;
            bubble.Clicked += () => ShowCard(host);
            _bubbles[h.WorkerKey] = bubble;
        }
        bubble.SetJob(job);
        // 放在「站著不動時」的頭頂上方（不跟著跳上跳下），並讓開頭上的特效（「…」；叫你時跳起來 +「！」）
        double clear = (pet.Calling ? 26 : 14) * pet.Scale;
        bubble.PlaceAbove((int)pet.Pos.X, (int)(pet.Pos.Y - pet.BodyHeight - clear));
    }

    private void HideBubble(PetHost h)
    {
        if (_bubbles.TryGetValue(h.WorkerKey, out var b) && b.Visible) b.Hide();
    }

    private void HideAllBubbles()
    {
        foreach (var b in _bubbles.Values) if (b.Visible) b.Hide();
        if (_card is { Visible: true }) _card.Hide();
    }

    private void KeepBubblesOnTop()
    {
        foreach (var b in _bubbles.Values) b.BringToTop();
    }

    // ───────── 小卡 ─────────

    private void ShowCard(PetHost h)
    {
        var job = _jobs.JobOf(h.WorkerKey);
        if (job == null) return;
        ShowCard(job);
    }

    private void ShowCard(Job job)
    {
        if (job.Pending && job.Kind != JobKind.Timer) _jobs.Acknowledge(job.Key);
        var host = job.Worker is { } w ? HostOf(w) : null;
        Point? near = host != null ? new Point((int)host.Pet.Pos.X, (int)(host.Pet.BodyRect.Top - 8 * host.Pet.Scale)) : Control.MousePosition;
        RefreshCard(job, near);
    }

    private void RefreshCard(Job job, Point? near)
    {
        _card ??= new JobCard();
        var host = job.Worker is { } w ? HostOf(w) : null;
        _card.ShowJob(job, host?.Pet.Def.Name, CardActions(job, host), near);
    }

    private List<(string, Action)> CardActions(Job job, PetHost? h)
    {
        var list = new List<(string, Action)>();
        void Hide() => _card?.Hide();
        if (CanGoTo(job)) list.Add(("切過去", () => { Hide(); GoTo(job); }));
        if (job.Kind == JobKind.Timer && h != null)
        {
            if (job.State == JobState.NeedsYou)
                list.Add((_timers.TryGetValue(h.WorkerKey, out var tr) && tr.Countdown.Repeat ? "開始下一段" : "知道了", () => TimerNext(h)));
            list.Add(("停止計時", () => { StopTimer(h); Hide(); }));
            return list;
        }
        if (job.Kind == JobKind.Command && h != null)
        {
            bool running = _commands.TryGetValue(h.WorkerKey, out var run) && run.Running;
            if (running) list.Add(("停止", () => run!.Cts?.Cancel()));
            else
            {
                list.Add(("再跑一次", () => RunCommand(h, scheduled: false)));
                list.Add(("改指令…", () => { Hide(); EditCommand(h); }));
            }
        }
        if (job.Kind == JobKind.Flow) AddFlowCardActions(job, list);
        list.Add(("收掉", () =>
        {
            if (FlowOfJob(job) is { } flow) StopFlow(flow);
            if (job.Kind == JobKind.Command && h != null && _commands.TryGetValue(h.WorkerKey, out var r)) r.Cts?.Cancel();
            _jobs.Remove(job.Key);
            Hide();
        }));
        return list;
    }

    // ───────── 指令 ─────────

    private CommandRun CommandState(PetHost h)
    {
        if (!_commands.TryGetValue(h.WorkerKey, out var run)) _commands[h.WorkerKey] = run = new CommandRun();
        return run;
    }

    private void EditCommand(PetHost h)
    {
        using var dlg = new CommandDialog(h.Pet.Def.Name, h.Entry.Command);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var c = dlg.Result;
        if (h.Temporary) KeepHelper(h); // 交代了工作 = 留下來
        h.Entry.Command = c;
        _settings.Save();
        var run = CommandState(h);
        run.LastHash = null;
        run.NextRun = c.RepeatMinutes > 0 && !dlg.RunNow ? DateTime.Now.AddMinutes(c.RepeatMinutes) : null;
        if (dlg.RunNow) RunCommand(h, scheduled: false, confirmed: true);
        else
            _jobs.Apply(new JobSignal(CommandKey(h), JobKind.Command, JobState.Idle)
            {
                Title = CommandTitle(c.Command),
                Text = c.RepeatMinutes > 0 ? $"每 {c.RepeatMinutes} 分鐘跑一次" : c.AutoStart ? "DesktopPet 開啟時會自動開始" : "準備好了，叫我就跑",
                Detail = "> " + c.Command,
            }, h.WorkerKey);
    }

    private void ForgetCommand(PetHost h)
    {
        if (_commands.Remove(h.WorkerKey, out var run)) run.Cts?.Cancel();
        _jobs.Remove(CommandKey(h));
        h.Entry.Command = null;
        _settings.Save();
    }

    /// <summary>不是 UTF-8 的輸出用系統的主控台字碼頁解讀（繁體中文 Windows = Big5）。</summary>
    private static readonly Lazy<Encoding?> ConsoleEncoding = new(() =>
    {
        try { return OutputLines.CodePage((int)Native.GetOEMCP()); }
        catch { return null; }
    });

    /// <summary>
    /// 寵物跑的指令、腳本多兩個環境變數：DesktopPet 的資料夾加到 PATH（可以直接寫 <c>DesktopPet signal …</c>），
    /// 以及 <c>DESKTOPPET</c> = DesktopPet.exe 的完整路徑。
    /// </summary>
    private static Dictionary<string, string?> CommandEnvironment()
    {
        var exe = AppExe;
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["DESKTOPPET"] = exe };
        if (Path.GetDirectoryName(exe) is { Length: > 0 } dir) env["PATH"] = CommandRunner.PathWith(dir);
        // Python 的輸出接到寵物（不是主控台）時會整批緩衝、用系統字碼頁：
        // 讓它一行一行馬上送出（::pet 的那幾行才不會等到結束才出現），並用 UTF-8（印 emoji 不會出錯）。
        // 你自己設過的就不動。
        foreach (var (name, value) in new[] { ("PYTHONUNBUFFERED", "1"), ("PYTHONIOENCODING", "utf-8") })
            if (Environment.GetEnvironmentVariable(name) == null) env[name] = value;
        return env;
    }

    private static string CommandTitle(string command)
    {
        var t = command.Trim().Replace("\r", " ").Replace("\n", " ");
        return t.Length > 32 ? t[..32] + "…" : t;
    }

    /// <summary>跑寵物負責的指令。有風險的指令每次都先問（排程的不會跑）。</summary>
    private async void RunCommand(PetHost h, bool scheduled, bool confirmed = false)
    {
        var c = h.Entry.Command;
        if (c == null || string.IsNullOrWhiteSpace(c.Command)) return;
        var run = CommandState(h);
        if (run.Running) return;
        var risks = CommandSafety.Risks(c.Command);
        if (risks.Count > 0)
        {
            run.NextRun = null;
            if (scheduled) return;
            // 對話框裡已經看過風險說明、按了「執行」也算確認過一次
            if (!confirmed && AskTopmost($"{h.Pet.Def.Name}要執行：\n\n{c.Command}\n\n這個指令可能：\n・{string.Join("\n・", risks)}\n\n確定要執行嗎？",
                    "確認執行指令", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
        }
        var folder = string.IsNullOrWhiteSpace(c.Folder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Environment.ExpandEnvironmentVariables(c.Folder);
        var key = CommandKey(h);
        var title = CommandTitle(c.Command);
        run.Running = true;
        run.NextRun = null;
        run.Cts = new CancellationTokenSource();
        _jobs.Apply(new JobSignal(key, JobKind.Command, JobState.Working)
        {
            Title = title, Text = "執行中…", Detail = $"> {c.Command}\n（在 {folder}）", Progress = null,
        }, h.WorkerKey);

        // 執行中：最新一行輸出（每秒顯示在頭上一次，見 JobTick）；腳本對寵物說的話（::pet）
        run.Latest = run.Shown = null;
        run.Talks = false;
        run.Title = null;
        lock (run) run.Marker = null;
        void OnLine(string line)
        {
            if (line.Trim().Length > 0) run.Latest = line.Trim();
        }
        void OnMarker(PetMarker m)
        {
            lock (run) run.Marker = Merge(run.Marker, m);
            if (m.Text != null) run.Talks = true;
            // 狀態變了（叫你、完成…）馬上反應；進度、一句話每秒套用一次
            if (m.State != null) _ui.Post(_ => { if (!_disposed && _pets.Contains(h)) ApplyMarkers(h, run); }, null);
        }

        CommandResult r;
        try
        {
            r = await CommandRunner.RunAsync(c.Command, folder, new CommandOptions
            {
                Timeout = c.TimeoutMinutes > 0 ? TimeSpan.FromMinutes(c.TimeoutMinutes) : null,
                Fallback = ConsoleEncoding.Value,
                OnLine = OnLine,
                OnMarker = OnMarker,
                Environment = CommandEnvironment(),
                Stop = ProcessTree.StopSparingWindows,
            }, run.Cts.Token);
        }
        catch (Exception ex)
        {
            r = new CommandResult { StartError = ex.Message, ExitCode = -1 };
        }
        finally
        {
            run.Running = false;
            run.FinishedAt = DateTime.Now;
        }
        if (_disposed || !_pets.Contains(h) || h.Entry.Command != c) return;

        bool first = run.LastHash == null;
        bool changed = !first && run.LastHash != r.OutputHash;
        run.LastHash = r.OutputHash;
        bool call = r.Cancelled ? false : c.Notify switch
        {
            "failed" => !r.Succeeded,
            "changed" => !r.Succeeded || changed || first && !scheduled,
            _ => true,
        };
        var summary = CommandRunner.Summary(r);
        var detail = $"> {c.Command}\n{r.Tail}\n\n（{summary}，花了 {CommandRunner.Format(r.Duration)}，{DateTime.Now:HH:mm} 結束）";
        var state = !call ? JobState.Idle : r.Succeeded ? JobState.Done : JobState.Failed;
        var text = c.Notify == "changed" && changed && r.Succeeded ? "輸出變了：" + summary : summary;
        lock (run) run.Marker = null;
        _jobs.Apply(new JobSignal(key, JobKind.Command, state) { Title = run.Title ?? title, Text = text, Detail = detail, Progress = null }, h.WorkerKey);
        if (c.RepeatMinutes > 0 && risks.Count == 0) run.NextRun = DateTime.Now.AddMinutes(c.RepeatMinutes);
    }

    private static PetMarker Merge(PetMarker? a, PetMarker b) => a == null ? b : new PetMarker
    {
        State = b.State ?? a.State,
        Text = b.Text ?? a.Text,
        Progress = b.Progress ?? a.Progress,
        Title = b.Title ?? a.Title,
    };

    /// <summary>套用腳本說的話（::pet）：狀態、一句話、進度、標題。</summary>
    private void ApplyMarkers(PetHost h, CommandRun run)
    {
        PetMarker? m;
        lock (run)
        {
            m = run.Marker;
            run.Marker = null;
        }
        if (m == null || !run.Running) return;
        if (m.Title != null) run.Title = m.Title;
        _jobs.Apply(new JobSignal(CommandKey(h), JobKind.Command, m.State)
        {
            Title = m.Title, Text = m.Text, Progress = m.Progress,
        }, h.WorkerKey);
    }

    // ───────── 計時 ─────────

    private void StartTimer(PetHost h, Countdown cd)
    {
        var run = new TimerRun { Countdown = cd };
        _timers[h.WorkerKey] = run;
        cd.Start(DateTime.Now);
        ApplyTimer(h, run);
        h.Pet.React("timer", "sparkle", "happy");
    }

    private void ApplyTimer(PetHost h, TimerRun run)
    {
        var key = TimerKey(h);
        if (run.Countdown.Over)
        {
            _timers.Remove(h.WorkerKey);
            _jobs.Remove(key);
            return;
        }
        var s = run.Countdown.Signal(key, DateTime.Now);
        // 狀態沒變就只更新文字和進度（不然「需要你」會一直重新叫）
        if (s.State == run.Applied) s = s with { State = null };
        else run.Applied = s.State;
        _jobs.Apply(s, h.WorkerKey);
    }

    /// <summary>時間到之後按「知道了」：番茄鐘開始下一段，一般計時結束。</summary>
    private void TimerNext(PetHost h)
    {
        if (!_timers.TryGetValue(h.WorkerKey, out var run)) return;
        _jobs.Acknowledge(TimerKey(h));
        run.Countdown.Next(DateTime.Now);
        run.Applied = null;
        ApplyTimer(h, run);
        if (_card is { Visible: true } card && card.JobKey == TimerKey(h) && run.Countdown.Over) card.Hide();
    }

    private void StopTimer(PetHost h)
    {
        _timers.Remove(h.WorkerKey);
        _jobs.Remove(TimerKey(h));
    }

    // ───────── 小幫手 ─────────

    /// <summary>臨時小幫手留下來，變成你的寵物。</summary>
    private void KeepHelper(PetHost h)
    {
        if (!h.Temporary) return;
        h.Temporary = false;
        _leaving.Remove(h);
        _jobs.SetTemporary(h.WorkerKey, false);
        if (!_settings.Pets.Contains(h.Entry)) _settings.Pets.Add(h.Entry);
        _settings.Save();
        RebuildPetMenus();
    }

    // ───────── 選單 ─────────

    private static string JobLine(Job job, string? pet)
        => $"{(job.Pending ? "● " : "")}{job.Title}：{Job.StateName(job.State)}{(job.Seen && job.State is JobState.NeedsYou or JobState.Done or JobState.Failed ? "（看過）" : "")}"
           + (pet != null ? $"　— {pet}" : "　— 等寵物有空");

    /// <summary>寵物右鍵選單的「工作」。</summary>
    private ToolStripMenuItem JobMenu(PetHost h)
    {
        var job = _jobs.JobOf(h.WorkerKey);
        var menu = new ToolStripMenuItem(job is { Ended: false } j0 ? $"工作：{j0.Title}（{Job.StateName(j0.State)}）" : "工作");
        if (job is { Ended: false } j)
        {
            menu.DropDownItems.Add(Item("打開小卡", () => ShowCard(j)));
            if (CanGoTo(j)) menu.DropDownItems.Add(Item("切過去", () => GoTo(j)));
            menu.DropDownItems.Add(Item("收掉這份工作", () =>
            {
                if (j.Kind == JobKind.Timer) StopTimer(h);
                else _jobs.Remove(j.Key);
            }));
            menu.DropDownItems.Add(new ToolStripSeparator());
        }

        if (h.Entry.Command is { } c)
        {
            var cm = new ToolStripMenuItem($"指令「{CommandTitle(c.Command)}」");
            bool running = _commands.TryGetValue(h.WorkerKey, out var run) && run.Running;
            if (running) cm.DropDownItems.Add(Item("停止", () => run!.Cts?.Cancel()));
            else cm.DropDownItems.Add(Item("現在跑一次", () => RunCommand(h, scheduled: false)));
            cm.DropDownItems.Add(Item("修改…", () => EditCommand(h)));
            cm.DropDownItems.Add(Item("不要了", () => ForgetCommand(h)));
            if (c.RepeatMinutes > 0)
                cm.DropDownItems.Add(new ToolStripMenuItem(
                    run?.NextRun is { } next ? $"下次：{next:HH:mm}" : $"每 {c.RepeatMinutes} 分鐘一次") { Enabled = false });
            menu.DropDownItems.Add(cm);
        }
        else menu.DropDownItems.Add(Item("幫我跑指令…", () => EditCommand(h)));

        var timer = new ToolStripMenuItem("計時");
        foreach (var m in new[] { 5, 10, 15, 25, 45, 60 })
        {
            int minutes = m;
            timer.DropDownItems.Add(Item($"{m} 分鐘", () => StartTimer(h, Countdown.Simple(TimeSpan.FromMinutes(minutes), $"{minutes} 分鐘"))));
        }
        timer.DropDownItems.Add(Item("番茄鐘（專心 25、休息 5）", () => StartTimer(h, Countdown.Pomodoro())));
        timer.DropDownItems.Add(Item("自訂…", () =>
        {
            using var dlg = new TimerDialog(h.Pet.Def.Name);
            if (dlg.ShowDialog() == DialogResult.OK) StartTimer(h, Countdown.Simple(TimeSpan.FromMinutes(dlg.Minutes), dlg.Label));
        }));
        if (_timers.ContainsKey(h.WorkerKey))
        {
            timer.DropDownItems.Add(new ToolStripSeparator());
            timer.DropDownItems.Add(Item("停止計時", () => StopTimer(h)));
        }
        menu.DropDownItems.Add(timer);

        menu.DropDownItems.Add(new ToolStripSeparator());
        var agents = Item("自動接回報來的工作（Claude Code、claude.ai、瀏覽器盯哨、流程、其他程式）", () =>
        {
            h.Entry.AcceptsAgents = !(h.Entry.AcceptsAgents ?? true) ? null : false;
            _settings.Save();
        });
        agents.Checked = h.Entry.AcceptsAgents ?? true;
        menu.DropDownItems.Add(agents);
        if (h.Temporary) menu.DropDownItems.Add(Item("留下來（變成我的寵物）", () => KeepHelper(h)));
        return menu;
    }

    /// <summary>系統匣的「工作」：所有工作、連接 Claude Code、擴充功能、設定。</summary>
    private ToolStripMenuItem JobsTrayMenu()
    {
        var menu = new ToolStripMenuItem("工作");
        menu.DropDownOpening += (_, _) => FillJobsTrayMenu(menu);
        menu.DropDownItems.Add(new ToolStripMenuItem("…"));
        return menu;
    }

    private void FillJobsTrayMenu(ToolStripMenuItem menu)
    {
        menu.DropDownItems.Clear();
        var jobs = _jobs.Jobs.Where(j => !j.Ended).OrderByDescending(j => j.Pending).ThenByDescending(j => j.Updated).ToList();
        if (jobs.Count == 0)
            menu.DropDownItems.Add(new ToolStripMenuItem("（現在沒有工作）") { Enabled = false });
        foreach (var j in jobs.Take(20))
        {
            var job = j;
            var host = job.Worker is { } w ? HostOf(w) : null;
            var mi = Item(JobLine(job, host?.Pet.Def.Name), () => ShowCard(job));
            if (host != null) mi.Image = Thumb(host.Pet.Def);
            menu.DropDownItems.Add(mi);
        }
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(Item("連接 Claude Code…", ShowClaudeHooks));
        menu.DropDownItems.Add(Item("瀏覽器擴充功能（claude.ai、盯網頁、下載）…", ShowBrowserExtension));
        menu.DropDownItems.Add(Item("讓其他程式回報…", ShowSignalHelp));
        menu.DropDownItems.Add(new ToolStripSeparator());
        var enabled = Item($"接收工作回報（本機 {_settings.Jobs.Port}）" + (_serverError != null && _server == null ? "：沒辦法啟動" : ""), () =>
        {
            _settings.Jobs.Enabled = !_settings.Jobs.Enabled;
            if (_settings.Jobs.Enabled) StartServer();
            else StopServer();
            _settings.Save();
        });
        enabled.Checked = _settings.Jobs.Enabled && _server != null;
        var helpers = Item("寵物都在忙時，叫臨時小幫手來", () => { _settings.Jobs.Helpers = !_settings.Jobs.Helpers; _settings.Save(); });
        helpers.Checked = _settings.Jobs.Helpers;
        var text = Item("工作進行中也在頭上顯示一句話", () => { _settings.Jobs.ShowWorkingText = !_settings.Jobs.ShowWorkingText; _settings.Save(); });
        text.Checked = _settings.Jobs.ShowWorkingText;
        var stand = Item("工作中站到工作的視窗上（終端機、VS Code、瀏覽器）", () => SetStandOnWorkWindows(!_settings.Jobs.StandOnWindows));
        stand.Checked = _settings.Jobs.StandOnWindows;
        stand.Enabled = _settings.WindowsArePlatforms;
        if (!_settings.WindowsArePlatforms) stand.ToolTipText = "要先打開「和資料夾視窗互動」";
        menu.DropDownItems.AddRange(new ToolStripItem[] { enabled, helpers, text, stand });
    }

    private static string AppExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DesktopPet.exe");

    private void ShowClaudeHooks()
    {
        using var dlg = new ClaudeHooksDialog(AppExe);
        dlg.ShowDialog();
    }

    private void ShowBrowserExtension()
    {
        var dir = AppPaths.BrowserExtension;
        var answer = AskTopmost(
            "瀏覽器擴充功能「DesktopPet 寵物小秘書」（實驗中）：\n"
            + "・claude.ai：回覆中 → 寵物專心工作；回覆完 → 開心地叫你；點寵物 → 切到那個分頁。\n"
            + "・盯網頁上的東西：聊天訊息、價格、數量、狀態…變了（或高於／低於某個數字）時寵物叫你；"
            + "聊天這種會自己更新的網頁即時通知，其他的網頁可以定時重新整理。按擴充功能的圖示 →「盯這個頁面上的東西…」。\n"
            + "・下載：比較久的下載會讓寵物顯示進度，下載完叫你。\n\n"
            + "安裝方法：\n"
            + "1. 打開 edge://extensions（Chrome：chrome://extensions）\n"
            + "2. 打開「開發人員模式」（Edge 在左邊，Chrome 在右上角）\n"
            + "3. 按「載入解壓縮」（Chrome：「載入未封裝項目」），選這個資料夾：\n"
            + dir + "\n"
            + "　※ 不是「套件擴充功能」／「封裝擴充功能」，那個只會做出 .crx 檔，不會安裝。\n"
            + "4. 按網址列旁的拼圖圖示 → DesktopPet 寵物小秘書 →「在工具列中顯示」，之後按它就有功能選單。\n"
            + "（已經裝過舊版的：在擴充功能頁面按它的「重新載入」↻）\n\n"
            + "擴充功能只讀你選的東西和 claude.ai 的狀態，只送到這台電腦上的 DesktopPet；"
            + "要盯的網站在你選的時候才會請你允許。\n\n"
            + "要現在打開這個資料夾嗎？",
            "瀏覽器擴充功能", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer == DialogResult.Yes) OpenPath(dir);
    }

    private void ShowSignalHelp()
    {
        var exe = AppExe;
        var example = $"\"{exe}\" signal --job build --state working --text \"建置中\"\n"
            + $"\"{exe}\" signal --job build --state done --text \"建置成功\"";
        var answer = AskTopmost(
            "任何程式、腳本都可以把工作狀態交給寵物（建置、備份、下載、CI…）：\n\n"
            + example + "\n\n"
            + "state：working（進行中）、needs-you（需要你）、done（完成）、failed（失敗）\n"
            + "其他：--title 標題　--progress 0.5　--detail 詳細內容　--ended（工作結束）\n\n"
            + $"也可以直接 POST JSON 到 http://127.0.0.1:{_settings.Jobs.Port}/v1/signal：\n"
            + "{\"job\":\"build\",\"state\":\"done\",\"text\":\"建置成功\"}\n\n"
            + "寵物替你跑的腳本更簡單：直接印出 ::pet 開頭的一行，例如 echo ::pet progress 40 正在壓縮、"
            + "echo ::pet needs-you 請插入隨身碟（「幫我跑指令」對話框裡有說明）。\n\n"
            + "要把範例複製到剪貼簿嗎？",
            "讓其他程式回報", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer == DialogResult.Yes)
        {
            try { Clipboard.SetText(example.Replace("\n", Environment.NewLine)); }
            catch (Exception ex) { Log.Error("複製到剪貼簿", ex); }
        }
    }

    private IEnumerable<string> JobDebugLines()
    {
        yield return $"工作回報 {(_server != null ? $"127.0.0.1:{_server.Port}" : _settings.Jobs.Enabled ? "沒辦法啟動：" + _serverError : "關閉")}　工作 {_jobs.Jobs.Count}　小幫手 {_pets.Count(p => p.Temporary)}";
        foreach (var j in _jobs.Jobs.Take(8))
            yield return $"  {j}" + (j.Worker is { } w ? $" → {HostOf(w)?.Pet.Def.Name}" : "");
    }
}

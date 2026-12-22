namespace DesktopPet.Core.Features.Jobs;

/// <summary>可以接工作的寵物（App 用自己的 key 代表一隻寵物）。</summary>
public sealed class JobWorker
{
    internal JobWorker(int key, bool acceptsAgents, bool temporary, DateTime now)
    {
        Key = key;
        AcceptsAgents = acceptsAgents;
        Temporary = temporary;
        FreeSince = now;
    }

    public int Key { get; }
    /// <summary>自動接 AI 的工作（Claude Code、claude.ai、其他程式的 signal）。</summary>
    public bool AcceptsAgents { get; internal set; }
    /// <summary>臨時小幫手：沒有空的寵物時叫出來的，沒事做一陣子就會離開。</summary>
    public bool Temporary { get; internal set; }
    /// <summary>上次負責的分組（同一個專案的新 session 優先交給牠）。</summary>
    public string? LastGroup { get; internal set; }
    /// <summary>從什麼時候開始沒有工作。</summary>
    public DateTime FreeSince { get; internal set; }
}

/// <summary>
/// 工作看板：收下各處來的狀態回報（<see cref="JobSignal"/>），決定由哪隻寵物負責。
/// <list type="bullet">
/// <item>每隻寵物同時只負責一份工作。</item>
/// <item>AI 的工作（Claude Code、claude.ai、signal）自動交給「自動接 AI 工作」而且有空的寵物；
///   同一個專案優先給上次負責的寵物；沒有空的寵物時發出 <see cref="WorkerWanted"/>（App 可以叫一隻臨時小幫手）。</item>
/// <item>指令、計時是指定給某隻寵物的工作（<see cref="Apply"/> 帶 worker）。</item>
/// <item>沒事的 session 不佔用寵物：只有開始做事（進行中、需要你…）時才會建立工作。</item>
/// </list>
/// 不是執行緒安全的：App 在 UI 執行緒上使用。
/// </summary>
public sealed class JobBoard
{
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly List<JobWorker> _workers = new();
    private readonly HashSet<string> _wanted = new(StringComparer.Ordinal);

    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    /// <summary>
    /// 寵物是哪一種（worker key → 品種 id）：給指定了 <see cref="Job.Pet"/> 的工作挑寵物用。
    /// 不能接工作的寵物（例如住在資料夾裡、資料夾沒開）回傳 null。
    /// </summary>
    public Func<int, string?>? PetOf { get; set; }
    /// <summary>沒在做事（看過、待命）多久的 AI 工作可以把寵物讓給新的工作（從進入目前的狀態算起）。</summary>
    public TimeSpan ReleaseAfter { get; set; } = TimeSpan.FromMinutes(10);
    /// <summary>瀏覽器分頁多久沒有回報就當作關掉了（擴充功能每幾秒回報一次）。</summary>
    public TimeSpan WebTimeout { get; set; } = TimeSpan.FromSeconds(90);
    /// <summary>多久沒有任何回報的工作就收掉。</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromHours(12);
    /// <summary>signal 回報的工作做完、看過之後多久收掉（從最後一次回報或看過算起，取比較晚的）。</summary>
    public TimeSpan SignalKeep { get; set; } = TimeSpan.FromMinutes(10);
    /// <summary>
    /// 這段時間內又收到一模一樣的回報（狀態、一句話、詳細內容都相同）= 重複的（例如設了兩個一樣的 hook），看過的不再叫。
    /// claude.ai 的分頁每幾秒就回報一次目前的狀態（心跳），所以 <see cref="JobKind.Web"/> 不管隔多久都算重複。
    /// </summary>
    public TimeSpan DuplicateWindow { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>某份工作有變化（狀態、文字、換了負責的寵物、結束）。</summary>
    public event Action<Job>? Changed;
    /// <summary>有一份 AI 工作需要寵物，但沒有空的寵物（每份工作只發一次）。</summary>
    public event Action<Job>? WorkerWanted;

    public IReadOnlyCollection<Job> Jobs => _jobs.Values;
    public IReadOnlyList<JobWorker> Workers => _workers;
    public Job? Get(string key) => _jobs.TryGetValue(key, out var j) ? j : null;
    public JobWorker? Worker(int key) => _workers.FirstOrDefault(w => w.Key == key);

    /// <summary>這隻寵物目前負責的工作。</summary>
    public Job? JobOf(int worker)
    {
        Job? best = null;
        foreach (var j in _jobs.Values)
            if (j.Worker == worker && (best == null || j.Updated > best.Updated)) best = j;
        return best;
    }

    public static bool IsAgentKind(JobKind k) => k is JobKind.ClaudeCode or JobKind.Web or JobKind.Signal or JobKind.Watch or JobKind.Flow or JobKind.Memory or JobKind.Reminder;

    // ───────── 寵物 ─────────

    public JobWorker AddWorker(int key, bool acceptsAgents, bool temporary = false)
    {
        if (Worker(key) is { } existing) return existing;
        var w = new JobWorker(key, acceptsAgents, temporary, Clock());
        _workers.Add(w);
        AssignWaiting();
        return w;
    }

    /// <summary>寵物離開了：牠負責的工作改成沒有人負責（之後有空的寵物會接手）。</summary>
    public void RemoveWorker(int key)
    {
        _workers.RemoveAll(w => w.Key == key);
        foreach (var j in _jobs.Values.Where(j => j.Worker == key).ToList())
        {
            j.Worker = null;
            Changed?.Invoke(j);
        }
        AssignWaiting();
    }

    /// <summary>臨時小幫手留下來（或反過來）。</summary>
    public void SetTemporary(int key, bool temporary)
    {
        if (Worker(key) is { } w) w.Temporary = temporary;
    }

    public void SetAcceptsAgents(int key, bool on)
    {
        if (Worker(key) is not { } w || w.AcceptsAgents == on) return;
        w.AcceptsAgents = on;
        if (!on && JobOf(key) is { } j && IsAgentKind(j.Kind)) Unassign(j);
        AssignWaiting();
    }

    // ───────── 回報 ─────────

    /// <summary>
    /// 收下一則回報。<paramref name="worker"/> 有值 = 指定由這隻寵物負責（指令、計時）。
    /// 回傳更新後的工作；沒事的 session 第一次回報（狀態是待命或沒有狀態）不會建立工作，回傳 null。
    /// </summary>
    public Job? Apply(JobSignal s, int? worker = null)
    {
        var now = Clock();
        if (!_jobs.TryGetValue(s.Key, out var job))
        {
            if (s.Ended) return null;
            if (worker == null && s.State is null or JobState.Idle) return null;
            job = new Job(s.Key, s.Kind, now) { Title = s.Title ?? s.Key };
            _jobs[s.Key] = job;
        }

        // 和上一則一模一樣的回報（心跳、同一個事件被送了兩次）：不是新的事，看過的不用再叫一次
        bool repeat = s.State is { } rs && rs == job.State && (s.Text ?? job.Text) == job.Text && (s.Detail ?? job.Detail) == job.Detail
            && (s.Kind == JobKind.Web || now - job.Updated < DuplicateWindow);

        // claude.ai：「回覆好了」變回待命 = 你在分頁裡看過了，記下這則回覆
        if (job.Kind == JobKind.Web && job.State == JobState.Done && s.State == JobState.Idle)
            job.SeenReply = Job.ReplyPrint(job.Text, job.Detail);

        if (s.Title != null) job.Title = s.Title;
        if (s.Text != null) job.Text = s.Text;
        if (s.Detail != null) job.Detail = s.Detail;
        if (s.Progress != null) job.Progress = Math.Clamp(s.Progress.Value, 0, 1);
        if (s.Window != 0) job.Window = s.Window;
        if (s.Group != null) job.Group = s.Group;
        if (s.Pet != null) job.Pet = s.Pet.Trim() is { Length: > 0 } pet ? pet : null;
        if (s.Quiet is { } quiet) job.Quiet = quiet;
        if (s.Place != null) job.Place = s.Place;
        job.Updated = now;

        if (s.State is { } st)
        {
            bool changed = st != job.State;
            if (changed) job.StateSince = now;
            // 新的「需要你」「完成」「失敗」：就算狀態一樣（例如連續兩個要核准的動作）也要再叫一次；
            // 一模一樣的重複回報不算（見上面的 repeat）
            bool again = changed || !repeat && st is JobState.NeedsYou or JobState.Done or JobState.Failed;
            // claude.ai 又回報「回覆好了」，但還是你看過的那一則（頁面重畫、偵測閃了一下）：不是新消息，不再叫
            // （這則回報沒有回覆的內容時不算：頁面改版讀不到回覆，每一則看起來都一樣，不能因此都不叫）
            if (st == JobState.Done && job.Kind == JobKind.Web && job.SeenReply != null
                && Job.SameReply(job.SeenReply, Job.ReplyPrint(job.Text, s.Detail)))
            {
                again = false;
                job.Seen = true;
            }
            if (again) job.Seen = false;
            // 你放下的工作有新消息（新的回覆、要你決定）：再交給寵物
            if (again && job.Dismissed && st is JobState.NeedsYou or JobState.Done or JobState.Failed) job.Dismissed = false;
            job.State = st;
            if (st != JobState.Working) job.Progress = s.Progress;
            if (again) job.Record(now);
        }

        if (s.Ended)
        {
            job.Ended = true;
            job.State = JobState.Idle;
            job.Seen = true;
            job.Record(now);
        }
        else if (job.Ended && s.State is { } again && again != JobState.Idle)
            job.Ended = false; // 同一個 key 又開始做事（例如分頁重新整理）

        if (worker is { } wk) Assign(job, wk);
        else if (job.Worker == null && IsActive(job)) TryAssign(job);
        Changed?.Invoke(job);
        return job;
    }

    /// <summary>使用者看過了（點了小卡、切到那個視窗）：寵物不再叫。</summary>
    public void Acknowledge(string key)
    {
        if (!_jobs.TryGetValue(key, out var j)) return;
        j.SeenAt = Clock();
        if (j.Kind == JobKind.Web && j.State == JobState.Done) j.SeenReply = Job.ReplyPrint(j.Text, j.Detail);
        if (j.Seen) return;
        j.Seen = true;
        Changed?.Invoke(j);
    }

    /// <summary>
    /// 放下一份工作：寵物不再負責、不再叫你，但工作還留在清單上（控制面板、系統匣的「工作」），可以再打開小卡。
    /// 之後有新消息（新的回覆、要你決定、失敗）時自動回來、交給寵物。
    /// 給「來源還在、之後還會再回報」的工作用（claude.ai 的對話、Claude Code 的 session）：
    /// 直接 <see cref="Remove"/> 的話，分頁的心跳是「待命」，不會再建立工作，你就再也打不開它了。
    /// </summary>
    public void Dismiss(string key)
    {
        if (!_jobs.TryGetValue(key, out var j) || j.Dismissed) return;
        j.Dismissed = true;
        j.SeenAt = Clock();
        if (j.Kind == JobKind.Web && j.State == JobState.Done) j.SeenReply = Job.ReplyPrint(j.Text, j.Detail);
        j.Seen = true;
        _wanted.Remove(key);
        Unassign(j, raise: false);
        Changed?.Invoke(j);
        AssignWaiting();
    }

    /// <summary>收掉一份工作（寵物放下它）。</summary>
    public void Remove(string key)
    {
        if (!_jobs.Remove(key, out var j)) return;
        _wanted.Remove(key);
        int? w = j.Worker;
        j.Worker = null;
        j.Ended = true;
        if (w != null && Worker(w.Value) is { } wk) wk.FreeSince = Clock();
        Changed?.Invoke(j);
        AssignWaiting();
    }

    /// <summary>指定由某隻寵物負責（牠原本負責的其他工作改成沒有人負責）。</summary>
    public void Assign(Job job, int worker)
    {
        if (job.Worker == worker) return;
        foreach (var other in _jobs.Values.Where(j => j != job && j.Worker == worker).ToList()) Unassign(other, raise: true);
        job.Worker = worker;
        _wanted.Remove(job.Key);
        if (Worker(worker) is { } w && job.Group != null) w.LastGroup = job.Group;
        Changed?.Invoke(job);
    }

    /// <summary>每秒呼叫一次：收掉結束、太久沒回報的工作；沒有人負責的工作再找一次寵物。</summary>
    public void Tick()
    {
        var now = Clock();
        foreach (var j in _jobs.Values.ToList())
        {
            var quiet = now - j.Updated;
            // 剛看過的（例如很久以前的通知，現在才點開小卡）：從看過的時候重新算，小卡不會一打開就被收掉
            var untouched = now - (j.SeenAt > j.Updated ? j.SeenAt : j.Updated);
            bool remove =
                j.Ended && quiet > TimeSpan.FromSeconds(3)
                || quiet > StaleAfter
                || j.Kind is (JobKind.Signal or JobKind.Watch or JobKind.Flow or JobKind.Memory or JobKind.Reminder) && !j.Pending && j.State != JobState.Working && untouched > SignalKeep;
            if (remove)
            {
                Remove(j.Key);
                continue;
            }
            if (j.Kind == JobKind.Web && !j.Ended && quiet > WebTimeout)
            {
                // 分頁不見了（關掉、瀏覽器結束）
                j.Ended = true;
                j.State = JobState.Idle;
                j.Seen = true;
                j.Updated = now;
                Changed?.Invoke(j);
            }
        }
        AssignWaiting();
    }

    // ───────── 分配 ─────────

    private static bool IsActive(Job j) => !j.Ended && !j.Dismissed && (j.State == JobState.Working || j.Pending);

    private void AssignWaiting()
    {
        foreach (var j in _jobs.Values.Where(j => j.Worker == null && IsActive(j) && IsAgentKind(j.Kind)).OrderBy(j => j.Updated).ToList())
            TryAssign(j);
    }

    /// <summary>這隻寵物現在可以接新的 AI 工作嗎？（沒工作、工作結束了、或負責的工作已經安靜很久）</summary>
    private bool IsFree(JobWorker w, DateTime now, bool requested = false)
    {
        // 指定給這種寵物的工作：牠沒勾「自動接回報來的工作」也可以接（例如讓一隻寵物只負責某個聊天對象）
        if (!w.AcceptsAgents && !requested) return false;
        var cur = JobOf(w.Key);
        // 用「進入目前狀態多久了」而不是「多久沒回報」：瀏覽器分頁每幾秒就回報一次（心跳），但可能早就沒事了
        return cur == null || cur.Ended
            || IsAgentKind(cur.Kind) && !cur.Pending && cur.State != JobState.Working && now - cur.StateSince > ReleaseAfter;
    }

    private void TryAssign(Job job)
    {
        // 已經有人負責了（例如 WorkerWanted 的處理函式馬上加了一隻寵物，牠就接走了）
        if (!IsAgentKind(job.Kind) || job.Worker != null) return;
        var now = Clock();
        bool Requested(JobWorker w)
            => job.Pet != null && PetOf?.Invoke(w.Key) is { } id && string.Equals(id, job.Pet, StringComparison.OrdinalIgnoreCase);
        var pick = _workers.Where(w => IsFree(w, now, Requested(w)))
            .OrderBy(w => Requested(w) ? 0 : 1)
            .ThenBy(w => job.Group != null && w.LastGroup == job.Group ? 0 : 1)
            .ThenBy(w => w.Temporary ? 1 : 0)
            .ThenBy(w => w.FreeSince)
            .FirstOrDefault();
        if (pick != null)
        {
            Assign(job, pick.Key);
            return;
        }
        if (_wanted.Add(job.Key)) WorkerWanted?.Invoke(job);
    }

    private void Unassign(Job j, bool raise = true)
    {
        if (j.Worker is { } w && Worker(w) is { } wk) wk.FreeSince = Clock();
        j.Worker = null;
        if (raise) Changed?.Invoke(j);
    }
}

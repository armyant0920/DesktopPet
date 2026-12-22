namespace DesktopPet.Core.Features.Jobs;

/// <summary>工作的狀態。寵物用肢體語言表現：不用讀字也看得懂。</summary>
public enum JobState
{
    /// <summary>待命：沒事（寵物照平常的樣子）。</summary>
    Idle,
    /// <summary>進行中：寵物專心做事。</summary>
    Working,
    /// <summary>需要你：等你核准、回覆、時間到了…寵物跳上跳下叫你。</summary>
    NeedsYou,
    /// <summary>完成：寵物開心一下，抱著一張小卡。</summary>
    Done,
    /// <summary>失敗：寵物頭暈，小卡寫著錯誤。</summary>
    Failed,
}

/// <summary>工作從哪裡來。</summary>
public enum JobKind
{
    /// <summary>Claude Code 的 session（hooks 回報）。</summary>
    ClaudeCode,
    /// <summary>瀏覽器裡的 claude.ai 對話（擴充功能回報）。</summary>
    Web,
    /// <summary>寵物替你執行的指令。</summary>
    Command,
    /// <summary>計時、番茄鐘。</summary>
    Timer,
    /// <summary>其他程式用 signal 回報的工作（建置腳本、CI…）。</summary>
    Signal,
    /// <summary>瀏覽器擴充功能的盯哨：網頁上盯著的東西變了。</summary>
    Watch,
    /// <summary>流程（觸發 → 照順序呼叫你的程式）。</summary>
    Flow,
    /// <summary>記憶體快用完了（見 <see cref="Memory.MemoryAlert"/>）。</summary>
    Memory,
    /// <summary>便利貼的提醒時間到了（見 <see cref="Notes.NoteSchedule"/>）。</summary>
    Reminder,
}

/// <summary>
/// 一則狀態回報。<see cref="State"/> 是 null = 狀態不變（只更新標題、文字）。
/// <see cref="Key"/> 決定是哪一份工作：同一個 Key 的回報會更新同一份工作。
/// </summary>
public sealed record JobSignal(string Key, JobKind Kind, JobState? State)
{
    /// <summary>標題（專案資料夾名稱、對話標題…）；null = 不變。</summary>
    public string? Title { get; init; }
    /// <summary>一句話（顯示在寵物頭上）；null = 不變。</summary>
    public string? Text { get; init; }
    /// <summary>詳細內容（點開小卡才看到：最後的回覆、指令輸出…）；null = 不變。</summary>
    public string? Detail { get; init; }
    /// <summary>進度 0～1；null = 不變。</summary>
    public double? Progress { get; init; }
    /// <summary>工作結束了（session 關掉、分頁關掉）。</summary>
    public bool Ended { get; init; }
    /// <summary>可以切過去的視窗（Windows 的 HWND；0 = 不知道）。</summary>
    public long Window { get; init; }
    /// <summary>
    /// 分組（例如 Claude Code 的專案資料夾）：同一組的新工作優先交給上次負責這組的寵物。
    /// </summary>
    public string? Group { get; init; }
    /// <summary>
    /// 想交給哪一種寵物（品種 id，例如 <c>mochi</c>）；null = 不變，空字串 = 不指定（交給任何有空的寵物）。
    /// 那隻寵物有空時優先交給牠，就算牠沒勾「自動接回報來的工作」也一樣；在忙的話交給別隻。
    /// </summary>
    public string? Pet { get; init; }
    /// <summary>安靜：只顯示對話框，寵物不跳起來、不做反應（null = 不變）。</summary>
    public bool? Quiet { get; init; }
    /// <summary>工作所在的瀏覽器視窗的位置提示（擴充功能提供；null = 不變）。App 用它找出真正的視窗。</summary>
    public WindowHint? Place { get; init; }
}

/// <summary>
/// 瀏覽器視窗的位置、大小（瀏覽器的座標，通常是 DPI 縮放前的像素）與目前分頁的標題（不知道 = null）。
/// 瀏覽器擴充功能拿不到 Windows 的視窗 Handle，App 用這些去對出是哪一個視窗。
/// </summary>
public sealed record WindowHint(double Left, double Top, double Width, double Height, string? Title);

/// <summary>工作紀錄的一筆。</summary>
public sealed record JobEvent(DateTime Time, JobState State, string? Text);

/// <summary>一份工作：由一隻寵物負責（也可能暫時沒有寵物負責）。</summary>
public sealed class Job
{
    internal Job(string key, JobKind kind, DateTime now)
    {
        Key = key;
        Kind = kind;
        Created = StateSince = Updated = now;
    }

    public string Key { get; }
    public JobKind Kind { get; }
    public string Title { get; internal set; } = "";
    public JobState State { get; internal set; }
    public string? Text { get; internal set; }
    public string? Detail { get; internal set; }
    public double? Progress { get; internal set; }
    public DateTime Created { get; }
    /// <summary>進入目前狀態的時間。</summary>
    public DateTime StateSince { get; internal set; }
    /// <summary>最後一次收到回報的時間。</summary>
    public DateTime Updated { get; internal set; }
    /// <summary>使用者已經看過目前的狀態（點過小卡、切過去了）：寵物不再叫。</summary>
    public bool Seen { get; internal set; }
    /// <summary>最後一次被看過的時間（點過小卡、切過去；沒看過 = <see cref="DateTime.MinValue"/>）。</summary>
    public DateTime SeenAt { get; internal set; } = DateTime.MinValue;
    public bool Ended { get; internal set; }
    /// <summary>
    /// 你把它放下了（<see cref="JobBoard.Dismiss"/>）：寵物不負責、不叫你，但還留在清單上可以再打開小卡。
    /// 有新的消息（新的回覆、要你決定）時自動變回 false、交給寵物。
    /// </summary>
    public bool Dismissed { get; internal set; }
    /// <summary>
    /// claude.ai 的對話：你看過的最後一則回覆（小卡、面板看過，或在分頁裡看過）。
    /// 頁面重畫、偵測閃一下又回報同一則「回覆好了」時，用它認出是看過的，不再叫你。
    /// </summary>
    internal string? SeenReply { get; set; }
    public long Window { get; internal set; }
    public string? Group { get; internal set; }
    /// <summary>想交給哪一種寵物（品種 id）；null = 誰都可以。</summary>
    public string? Pet { get; internal set; }
    /// <summary>安靜：只顯示對話框，寵物不跳起來叫你。</summary>
    public bool Quiet { get; internal set; }
    /// <summary>工作所在的瀏覽器視窗的位置提示（最後一次回報的）。</summary>
    public WindowHint? Place { get; internal set; }
    /// <summary>負責的寵物（<see cref="JobBoard.AddWorker"/> 的 key）；null = 沒有寵物負責。</summary>
    public int? Worker { get; internal set; }

    private readonly List<JobEvent> _history = new();
    /// <summary>最近的狀態變化（最多 50 筆）。</summary>
    public IReadOnlyList<JobEvent> History => _history;

    /// <summary>寵物需要表現出來的狀態（看過的「需要你」「完成」「失敗」不再叫、不再抱著小卡）。</summary>
    public bool Pending => !Seen && State is JobState.NeedsYou or JobState.Done or JobState.Failed;
    /// <summary>寵物還在忙這份工作（進行中、等你回覆、有還沒看的結果）：工作中的寵物站在工作的視窗上。</summary>
    public bool AtWork => !Ended && IsAtWork(State, Seen);

    public static bool IsAtWork(JobState? state, bool seen)
        => state is JobState.Working or JobState.NeedsYou || !seen && state is JobState.Done or JobState.Failed;

    /// <summary>一則回覆的指紋：一句話＋詳細內容的開頭（空白不算；結尾可能因為頁面重畫而不同，只比開頭）。</summary>
    internal static string ReplyPrint(string? text, string? detail)
    {
        static string Squash(string? s) => s == null ? "" : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var d = Squash(detail);
        return Squash(text) + "\n" + (d.Length > 300 ? d[..300] : d);
    }

    /// <summary>
    /// 兩個指紋是不是同一則回覆：一句話相同，詳細內容其中一個是另一個的開頭
    /// （頁面重畫時結尾可能多了或少了按鈕的字）。不知道內容（詳細內容是空的）時不算。
    /// </summary>
    internal static bool SameReply(string a, string b)
    {
        int ia = a.IndexOf('\n'), ib = b.IndexOf('\n');
        if (ia < 0 || ib < 0 || !a.AsSpan(0, ia).SequenceEqual(b.AsSpan(0, ib))) return false;
        var da = a[(ia + 1)..];
        var db = b[(ib + 1)..];
        if (da.Length == 0 || db.Length == 0) return false;
        return da.StartsWith(db, StringComparison.Ordinal) || db.StartsWith(da, StringComparison.Ordinal);
    }

    internal void Record(DateTime now)
    {
        if (_history.Count > 0 && _history[^1].State == State && _history[^1].Text == Text) return;
        _history.Add(new JobEvent(now, State, Text));
        if (_history.Count > 50) _history.RemoveAt(0);
    }

    public override string ToString() => $"{Key} {State}{(Seen ? "(看過)" : "")} 「{Title}」 {Text}";

    /// <summary>狀態的中文名稱。</summary>
    public static string StateName(JobState s) => s switch
    {
        JobState.Working => "進行中",
        JobState.NeedsYou => "需要你",
        JobState.Done => "完成",
        JobState.Failed => "失敗",
        _ => "待命",
    };
}

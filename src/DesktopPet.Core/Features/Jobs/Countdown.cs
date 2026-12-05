namespace DesktopPet.Core.Features.Jobs;

/// <summary>計時的一段（例如番茄鐘的「專心 25 分鐘」）。</summary>
public sealed record TimerPhase(string Label, TimeSpan Length, string DoneText);

/// <summary>
/// 倒數計時／番茄鐘。時間到 = 需要你；按下「知道了」（<see cref="Next"/>）才開始下一段。
/// 這樣不會在你沒注意到的時候自己跑完好幾輪。
/// </summary>
public sealed class Countdown
{
    private readonly List<TimerPhase> _phases;

    public Countdown(IEnumerable<TimerPhase> phases, bool repeat, string title)
    {
        _phases = phases.ToList();
        if (_phases.Count == 0) throw new ArgumentException("至少要有一段", nameof(phases));
        Repeat = repeat;
        Title = title;
    }

    public string Title { get; }
    public bool Repeat { get; }
    public IReadOnlyList<TimerPhase> Phases => _phases;
    public int PhaseIndex { get; private set; }
    public TimerPhase Phase => _phases[PhaseIndex];
    public DateTime? StartedAt { get; private set; }
    public DateTime? EndsAt => StartedAt + Phase.Length;
    /// <summary>全部跑完了（不重複的計時，最後一段按過「知道了」）。</summary>
    public bool Over { get; private set; }
    /// <summary>重複了幾次（番茄鐘一整組跑完算一次）。</summary>
    public int Cycle { get; private set; }

    public static Countdown Simple(TimeSpan length, string label)
    {
        var name = string.IsNullOrWhiteSpace(label) ? "計時" : label.Trim();
        return new Countdown(new[] { new TimerPhase(name, length, $"時間到：{name}") }, repeat: false, name);
    }

    public static Countdown Pomodoro(int work = 25, int shortBreak = 5, int longBreak = 15, int rounds = 4)
    {
        var list = new List<TimerPhase>();
        for (int i = 1; i <= Math.Max(1, rounds); i++)
        {
            list.Add(new TimerPhase("專心", TimeSpan.FromMinutes(work), "休息一下吧"));
            list.Add(i < rounds
                ? new TimerPhase("休息", TimeSpan.FromMinutes(shortBreak), "回來專心囉")
                : new TimerPhase("長休息", TimeSpan.FromMinutes(longBreak), "新的一輪開始囉"));
        }
        return new Countdown(list, repeat: true, "番茄鐘");
    }

    public void Start(DateTime now)
    {
        StartedAt = now;
        Over = false;
    }

    public TimeSpan Remaining(DateTime now)
        => EndsAt is { } e ? (e - now < TimeSpan.Zero ? TimeSpan.Zero : e - now) : Phase.Length;

    public bool TimeUp(DateTime now) => StartedAt != null && now >= EndsAt;

    /// <summary>時間到之後，使用者按下「知道了」：開始下一段（沒有下一段就結束）。</summary>
    public void Next(DateTime now)
    {
        if (PhaseIndex + 1 < _phases.Count) PhaseIndex++;
        else if (Repeat)
        {
            PhaseIndex = 0;
            Cycle++;
        }
        else
        {
            Over = true;
            StartedAt = null;
            return;
        }
        Start(now);
    }

    /// <summary>目前的狀態（App 每秒送一次給 <see cref="JobBoard"/>）。</summary>
    public JobSignal Signal(string key, DateTime now)
    {
        var s = new JobSignal(key, JobKind.Timer, null) { Title = Title };
        if (Over || StartedAt == null) return s with { State = JobState.Idle, Text = "計時結束", Progress = null };
        if (TimeUp(now)) return s with { State = JobState.NeedsYou, Text = Phase.DoneText, Progress = 1 };
        var left = Remaining(now);
        double progress = Phase.Length.TotalSeconds <= 0 ? 1 : 1 - left.TotalSeconds / Phase.Length.TotalSeconds;
        return s with { State = JobState.Working, Text = $"{Phase.Label}　剩 {CommandRunner.Format(left)}", Progress = progress };
    }
}

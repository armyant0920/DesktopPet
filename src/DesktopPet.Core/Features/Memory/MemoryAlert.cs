namespace DesktopPet.Core.Features.Memory;

/// <summary>記憶體提醒的設定。</summary>
public sealed record MemoryAlertOptions
{
    public bool Enabled { get; init; } = true;
    /// <summary>用量到幾 % 要叫你。</summary>
    public double Threshold { get; init; } = 85;
    /// <summary>超過門檻要持續多久才算（開大程式時短暫衝高不叫）。</summary>
    public TimeSpan Sustain { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>同一次「很高」裡，叫過之後多久之內不再叫（一直很高的話，過了這段時間再提一次，只顯示對話框）。</summary>
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>任何兩次叫你之間至少隔多久（降下來又升上去、衝過 95% 都算）：用量在門檻附近上上下下時不會一直叫。</summary>
    public TimeSpan MinGap { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>到這裡不管冷卻，再叫一次（每一次「很高」只叫一次）。</summary>
    public double Urgent { get; init; } = 95;
    /// <summary>降到門檻減這麼多以下 = 已經好了：收起提醒、重新計算。</summary>
    public double Rearm { get; init; } = 5;
}

public enum MemoryAlertAction
{
    /// <summary>不用做什麼。</summary>
    None,
    /// <summary>叫你。</summary>
    Raise,
    /// <summary>已經降下來了：收起還沒看的提醒。</summary>
    Clear,
}

/// <summary>
/// 什麼時候叫你。「一次很高」= 超過門檻並且持續 <see cref="MemoryAlertOptions.Sustain"/>，到降到門檻減 <see cref="MemoryAlertOptions.Rearm"/> 以下為止。
/// <list type="bullet">
/// <item>一次很高裡：第一次叫你；之後每 <see cref="MemoryAlertOptions.Cooldown"/> 提一次（<see cref="Repeat"/>，App 只顯示對話框、寵物不跳）；
///   衝過 <see cref="MemoryAlertOptions.Urgent"/> 時不管冷卻再叫一次，但一次很高裡只有一次（在 90～95% 上下跳不會一直叫）。</item>
/// <item>任何兩次叫你之間至少隔 <see cref="MemoryAlertOptions.MinGap"/>（降下來又馬上升上去不算新的一次）。</item>
/// <item>你按了「降下來之前不要叫我」（<see cref="Mute"/>）：這一次很高結束前都不叫，連 95% 也不叫。</item>
/// <item><paramref name="quiet"/>（專注模式、全螢幕）時先不叫，等安靜結束、還是很高再叫。</item>
/// </list>
/// </summary>
public sealed class MemoryAlert
{
    private DateTime? _above;
    private DateTime? _raised;
    private bool _urgentRaised;
    /// <summary>叫過、還沒降下來。</summary>
    public bool Active { get; private set; }
    /// <summary>你說了「降下來之前不要叫我」。</summary>
    public bool Muted { get; private set; }
    /// <summary>上一次的 <see cref="MemoryAlertAction.Raise"/> 是同一次很高裡的再提醒（不是第一次、也不是衝過 95%）。</summary>
    public bool Repeat { get; private set; }

    public MemoryAlertAction Update(double percent, DateTime now, MemoryAlertOptions o, bool quiet = false)
    {
        if (!o.Enabled)
        {
            Reset();
            return MemoryAlertAction.None;
        }
        if (percent < o.Threshold - o.Rearm)
        {
            bool wasActive = Active;
            EndEpisode();
            return wasActive ? MemoryAlertAction.Clear : MemoryAlertAction.None;
        }
        if (percent < o.Threshold)
        {
            _above = null;
            return MemoryAlertAction.None;
        }
        _above ??= now;
        if (now - _above.Value < o.Sustain || quiet || Muted) return MemoryAlertAction.None;

        bool gapOk = _raised == null || now - _raised.Value >= o.MinGap;
        bool first = !Active;
        bool urgent = percent >= o.Urgent && !_urgentRaised;
        bool due = first || now - _raised!.Value >= o.Cooldown;
        if (!gapOk || !urgent && !due) return MemoryAlertAction.None;
        Repeat = !first && !urgent;
        _raised = now;
        if (percent >= o.Urgent) _urgentRaised = true;
        Active = true;
        return MemoryAlertAction.Raise;
    }

    /// <summary>「降下來之前不要叫我」：這一次很高結束（降到門檻減 Rearm 以下）之前都不叫。</summary>
    public void Mute()
    {
        Muted = true;
        Active = true;
    }

    /// <summary>這一次很高結束了（叫過的時間留著：馬上又升上去不會立刻再叫）。</summary>
    private void EndEpisode()
    {
        _above = null;
        _urgentRaised = false;
        Active = false;
        Muted = false;
        Repeat = false;
    }

    /// <summary>從頭開始（改了設定）。</summary>
    public void Reset()
    {
        EndEpisode();
        _raised = null;
    }
}

namespace DesktopPet.Core.Features.Memory;

/// <summary>記憶體提醒的設定。</summary>
public sealed record MemoryAlertOptions
{
    public bool Enabled { get; init; } = true;
    /// <summary>用量到幾 % 要叫你。</summary>
    public double Threshold { get; init; } = 85;
    /// <summary>超過門檻要持續多久才算（開大程式時短暫衝高不叫）。</summary>
    public TimeSpan Sustain { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>叫過之後多久之內不再叫（一直很高的話，過了這段時間再叫一次）。</summary>
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>到這裡不管冷卻，再叫一次（每次升上來只叫一次）。</summary>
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
/// 什麼時候叫你：超過門檻並且持續 <see cref="MemoryAlertOptions.Sustain"/>；叫過之後 <see cref="MemoryAlertOptions.Cooldown"/> 內不再叫，
/// 但衝過 <see cref="MemoryAlertOptions.Urgent"/> 時會再叫一次；降到門檻減 <see cref="MemoryAlertOptions.Rearm"/> 以下就重新計算。
/// <paramref name="quiet"/>（專注模式、全螢幕）時先不叫，等安靜結束、還是很高再叫。
/// </summary>
public sealed class MemoryAlert
{
    private DateTime? _above;
    private DateTime? _raised;
    private bool _urgentRaised;
    /// <summary>叫過、還沒降下來。</summary>
    public bool Active { get; private set; }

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
            Reset();
            return wasActive ? MemoryAlertAction.Clear : MemoryAlertAction.None;
        }
        if (percent < o.Urgent - o.Rearm) _urgentRaised = false;
        if (percent < o.Threshold)
        {
            _above = null;
            return MemoryAlertAction.None;
        }
        _above ??= now;
        if (now - _above.Value < o.Sustain || quiet) return MemoryAlertAction.None;

        bool urgent = percent >= o.Urgent && !_urgentRaised;
        bool due = _raised == null || now - _raised.Value >= o.Cooldown;
        if (!urgent && !due) return MemoryAlertAction.None;
        _raised = now;
        if (percent >= o.Urgent) _urgentRaised = true;
        Active = true;
        return MemoryAlertAction.Raise;
    }

    public void Reset()
    {
        _above = null;
        _raised = null;
        _urgentRaised = false;
        Active = false;
    }
}

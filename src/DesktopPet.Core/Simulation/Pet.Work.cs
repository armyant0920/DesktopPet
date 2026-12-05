using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 寵物替你做的工作（看著 Claude 的對話、跑指令、計時…）：工作的內容與狀態由 App 的 <see cref="JobBoard"/> 管理，
/// 這裡只負責「寵物看起來在做什麼」。
/// <list type="bullet">
/// <item>進行中：大部分時間低頭專心工作（<c>work</c>），偶爾走動一下，不會睡覺。</item>
/// <item>需要你、還沒看：跳起來揮手（<c>call</c>），一開始會走近滑鼠一點；一分半之後安靜下來，只偶爾揮一下。</item>
/// <item>完成／失敗：做一次反應（開心／冒汗），之後恢復平常。</item>
/// </list>
/// </summary>
public sealed partial class Pet
{
    /// <summary>手上工作的狀態（null = 沒有工作）。</summary>
    public JobState? Work { get; private set; }
    /// <summary>使用者已經看過目前的結果（點過寵物或卡片）。</summary>
    public bool WorkSeen { get; private set; }
    /// <summary>目前的工作狀態持續了幾秒。</summary>
    public double WorkStateTime { get; private set; }

    /// <summary>有工作在進行中，或在等你：不睡覺。</summary>
    public bool OnDuty => Work == JobState.Working || Calling;
    /// <summary>需要你，而且你還沒看。</summary>
    public bool Calling => Work == JobState.NeedsYou && !WorkSeen;

    /// <summary>App 每一格（或狀態改變時）告訴寵物目前的工作狀態；狀態變了會立刻做出反應。</summary>
    public void SetWork(JobState? state, bool seen)
    {
        if (state == JobState.Idle) state = null;
        bool changed = state != Work;
        bool wasCalling = Calling;
        Work = state;
        WorkSeen = seen;
        if (changed) WorkStateTime = 0;
        if (PreviewMode) return;

        if (Calling && !wasCalling) StartCalling();
        else if (changed) switch (state)
        {
            case JobState.Working:
                if (!Asleep && Brain.Current is not { Important: true }) RunWork(new WorkBehavior());
                else if (Asleep && !ForcedSleep) React("job_start", null, "wake");
                break;
            case JobState.Done:
                if (!seen) React("job_done", "sparkle", "happy");
                break;
            case JobState.Failed:
                if (!seen) React("job_failed", "sweat", "surprised");
                break;
        }
    }

    private void StartCalling()
    {
        if (Dragged || IsBusyInAir || ForcedSleep || InTheWay || Clinging || Scripted) return; // 之後 Brain 會排
        Asleep = false;
        RunWork(new CallBehavior());
    }

    private void RunWork(Behavior b)
    {
        if (Dragged || IsBusyInAir || ForcedSleep || InTheWay || Clinging || Scripted) return;
        // 工作所在的視窗還沒到：先過去
        if (HomeBehavior.ShouldStart(this)) b = HomeBehavior.For(this);
        Brain.Run(this, b);
    }

    private void UpdateWork(double dt)
    {
        if (Work != null) WorkStateTime += dt;
    }
}

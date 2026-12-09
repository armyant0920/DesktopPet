using DesktopPet.Core.Definitions;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Simulation;

/// <summary>決定寵物下一步要做什麼：依 pet.json 的 brain 權重隨機挑選行為，並逐步執行。</summary>
public sealed class Brain
{
    private readonly List<Behavior> _behaviors = new();
    private Behavior? _current;
    private IEnumerator<Step>? _steps;
    private Step? _step;
    private string? _lastName;

    public string? CurrentName => _current?.Name;
    public Behavior? Current => _current;
    public Step? CurrentStep => _step;
    public IReadOnlyList<Behavior> Behaviors => _behaviors;

    public Brain(PetDefinition def)
    {
        foreach (var cfg in def.Brain)
            if (cfg.Weight > 0 && BehaviorRegistry.Create(cfg) is { } b)
                _behaviors.Add(b);
    }

    /// <summary>
    /// 最近一次出錯（行為、步驟或挑下一件事時丟出例外；App 拿去寫記錄，<see cref="TakeError"/> 讀了就清掉）。
    /// 出錯的行為會被停掉，下一格改做別的：一個行為的 bug 不會讓寵物卡住，也不會拖累別的寵物。
    /// </summary>
    public (string Where, Exception Error)? LastError { get; private set; }
    public int ErrorCount { get; private set; }

    public (string Where, Exception Error)? TakeError()
    {
        var e = LastError;
        LastError = null;
        return e;
    }

    public void Update(Pet pet, double dt)
    {
        try { Step(pet, dt); }
        catch (Exception ex) { Fail(pet, ex); }
    }

    private void Step(Pet pet, double dt)
    {
        if (_steps == null)
        {
            var next = PickNext(pet);
            if (next == null)
            {
                if (pet.Def.Clip("idle") is { } idle && pet.Anim.Current != idle) pet.Anim.Play(idle);
                return;
            }
            Start(pet, next);
        }
        for (int guard = 0; guard < 8 && _steps != null; guard++)
        {
            if (_step == null)
            {
                bool more;
                try { more = _steps.MoveNext(); }
                catch (Exception ex) { Record(ex); more = false; }
                if (!more)
                {
                    Finish(pet);
                    return;
                }
                _step = _steps.Current;
                _step.Begin(pet);
            }
            if (_step.Update(pet, dt))
            {
                _step.End(pet);
                _step = null;
                dt = 0;
                continue;
            }
            return;
        }
    }

    private void Record(Exception ex)
    {
        LastError = ($"{_current?.Name ?? "挑下一件事"}{(_step != null ? "／" + _step.GetType().Name : "")}", ex);
        ErrorCount++;
    }

    /// <summary>出錯了：記下來、停掉目前的行為（停的時候再出錯也不管），下一格重新挑。</summary>
    private void Fail(Pet pet, Exception ex)
    {
        Record(ex);
        try { Interrupt(pet); }
        catch
        {
            try { _steps?.Dispose(); } catch { }
            _steps = null;
            _step = null;
            _current = null;
            pet.Motor = Motor.None;
        }
        // 至少不要停在某個動作的最後一格
        try
        {
            if (!pet.IsBusyInAir && !pet.Dragged && pet.Def.Clip("idle") is { } idle && pet.Anim.Current != idle) pet.Anim.Play(idle);
        }
        catch { }
    }

    /// <summary>立刻改做某件事（反應、強制睡覺…）。</summary>
    public void Run(Pet pet, Behavior behavior)
    {
        Interrupt(pet);
        Start(pet, behavior);
    }

    /// <summary>停掉目前的行為。步驟或行為收尾時出錯也一定會停乾淨（錯誤記在 <see cref="LastError"/>）。</summary>
    public void Interrupt(Pet pet)
    {
        try { _step?.End(pet); } catch (Exception ex) { Record(ex); }
        _step = null;
        try { _current?.OnStop(pet); } catch (Exception ex) { Record(ex); }
        try { _steps?.Dispose(); } catch (Exception ex) { Record(ex); }
        _steps = null;
        _current = null;
        pet.Motor = Motor.None;
    }

    private void Start(Pet pet, Behavior b)
    {
        _current = b;
        _steps = b.Run(pet).GetEnumerator();
        _step = null;
        _lastName = b.Name;
    }

    private void Finish(Pet pet)
    {
        _current?.OnStop(pet);
        _steps?.Dispose();
        _steps = null;
        _current = null;
        _step = null;
    }

    private Behavior? PickNext(Pet pet)
    {
        // 內建的優先事項：抓在牆上就先處理好；專注模式繼續睡；住在資料夾裡的寵物不在家就回家、工作中的寵物到工作的視窗上（工作結束就跳下來）；
        // 在活動範圍外面就回去；和別的寵物疊在一起就挪開；手上的工作需要你就叫你（打字時讓路、撞到別的寵物是 Pet 直接打斷，不在這裡）
        if (pet.Clinging) return new HoldOnBehavior();
        if (pet.ForcedSleep && (pet.Grounded || pet.Def.Movement.Mode == MoveMode.Float))
            return new SleepBehavior { Forced = true, Config = new BehaviorConfig { Name = "sleep" } };
        // 被選到（你在看牠的對話框、選單、小卡）：原地等你
        if (pet.Held && !pet.IsBusyInAir) return new HeldBehavior();
        if (HomeBehavior.ShouldStart(pet)) return HomeBehavior.For(pet);
        if (pet.ShouldLeaveWorkWindow() && new HopDownBehavior { Config = new BehaviorConfig { Name = "hopDown" } } is var down && down.CanStart(pet)) return down;
        if (ReturnToAreaBehavior.ShouldStart(pet)) return new ReturnToAreaBehavior();
        // 和別的寵物擠在一起：先挪到旁邊
        if (MakeRoomBehavior.ShouldStart(pet)) return new MakeRoomBehavior();
        // 替你做的工作：需要你就揮手叫你；進行中大部分時間在工作，偶爾走動一下
        if (CallBehavior.ShouldStart(pet)) return new CallBehavior();
        if (pet.Work == JobState.Working && pet.Rng.Chance(0.7)) return new WorkBehavior();
        var candidates = _behaviors.Where(b => b.CanStart(pet)).ToList();
        if (candidates.Count == 0) return null;
        return pet.Rng.PickWeighted(candidates, b =>
        {
            double w = b.Config.Weight;
            if (b.Name == _lastName && b.Name != "idle") w *= 0.3;
            return w;
        });
    }
}

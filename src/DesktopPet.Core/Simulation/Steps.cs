using DesktopPet.Core.Animation;
using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 行為腳本的「一個步驟」。行為用 C# iterator（yield return）把步驟串起來，
/// 例如：yield return new PlayStep("sleep_start"); yield return new WalkTo(x);
/// </summary>
public abstract class Step
{
    public virtual void Begin(Pet pet) { }
    /// <summary>回傳 true 代表此步驟完成。</summary>
    public abstract bool Update(Pet pet, double dt);
    public virtual void End(Pet pet) { }
}

/// <summary>立即執行一段程式。</summary>
public sealed class DoStep : Step
{
    private readonly Action<Pet> _action;
    public DoStep(Action<Pet> action) => _action = action;
    public override void Begin(Pet pet) => _action(pet);
    public override bool Update(Pet pet, double dt) => true;
}

/// <summary>播放動畫。非循環動畫播完就結束；循環動畫播放 seconds 秒（未指定則播一輪）。</summary>
public sealed class PlayStep : Step
{
    private readonly string _clip;
    private readonly double? _seconds;
    private readonly Func<Pet, bool>? _until;
    private double _t;
    private Clip? _c;

    public PlayStep(string clip, double? seconds = null, Func<Pet, bool>? until = null)
    {
        _clip = clip;
        _seconds = seconds;
        _until = until;
    }

    public override void Begin(Pet pet)
    {
        _c = pet.Def.Clip(_clip);
        if (_c != null) pet.Anim.Play(_c, restart: true);
    }

    public override bool Update(Pet pet, double dt)
    {
        if (_c == null) return true;
        _t += dt;
        if (_until != null && _until(pet)) return true;
        if (_seconds is { } s) return _t >= s;
        if (_c.Loop) return pet.Anim.LoopCount >= 1 || pet.Anim.Current != _c;
        return pet.Anim.Current != _c || pet.Anim.Finished;
    }
}

/// <summary>待機一段時間（播放 idle，並偶爾轉頭看滑鼠）。</summary>
public sealed class IdleStep : Step
{
    private readonly double _seconds;
    private readonly string _clip;
    private double _t;

    public IdleStep(double seconds, string clip = "idle")
    {
        _seconds = seconds;
        _clip = clip;
    }

    public override void Begin(Pet pet)
    {
        if (pet.Def.Clip(_clip) is { } c) pet.Anim.Play(c);
    }

    public override bool Update(Pet pet, double dt)
    {
        _t += dt;
        if (pet.Anim.Current?.Name != _clip && pet.Def.Clip(_clip) is { } c && (pet.Anim.Finished || pet.Anim.Current?.Loop == true))
            pet.Anim.Play(c);
        pet.FaceCursorIfNear();
        return _t >= _seconds;
    }
}

/// <summary>Bumped = 撞到別的寵物。</summary>
public enum MoveResult { None, Arrived, Blocked, Wall, Edge, Fell, Bumped }

/// <summary>在目前站的平台上走到某個 x。</summary>
public sealed class WalkTo : Step
{
    private readonly double _target;
    private readonly double _speedMul;
    private readonly bool _allowDrop;
    private readonly string _clipName;
    private Clip? _clip;
    private bool _turning;
    private bool _stopRequested;
    private int _lastLoop;
    private double _hopDist;
    private double _t;
    public MoveResult Result { get; private set; }

    public WalkTo(double targetX, double speedMul = 1, bool allowDrop = false, string clip = "walk")
    {
        _target = targetX;
        _speedMul = speedMul;
        _allowDrop = allowDrop;
        _clipName = clip;
    }

    public override void Begin(Pet pet)
    {
        _clip = pet.Def.Clip(_clipName) ?? pet.Def.Clip("walk");
        int dir = Math.Sign(_target - pet.Pos.X);
        if (dir == 0 || _clip == null) { Result = MoveResult.Arrived; _stopRequested = true; return; }
        if (dir != pet.Facing && pet.Def.Clip("turn") is { } turn && pet.Def.Movement.Mode == MoveMode.Hop)
        {
            _turning = true;
            pet.Anim.Play(turn, restart: true);
        }
        pet.Facing = dir;
        if (!_turning) StartMoving(pet);
    }

    private void StartMoving(Pet pet)
    {
        pet.Anim.Play(_clip!, restart: pet.Anim.Current != _clip);
        _lastLoop = pet.Anim.LoopCount;
        _hopDist = pet.Def.Movement.Speed * pet.Scale * _speedMul * AnimationPlayer.DriveIntegral(_clip!);
        pet.Motor = new Motor(MotorKind.Walk, _target, default, _speedMul, _allowDrop);
        pet.LastMove = MoveResult.None;
    }

    public override bool Update(Pet pet, double dt)
    {
        _t += dt;
        if (_clip == null) return true;
        if (_turning)
        {
            if (pet.Anim.Finished || pet.Anim.Current?.Name != "turn")
            {
                _turning = false;
                StartMoving(pet);
            }
            return false;
        }
        if (!pet.Grounded && pet.Def.Movement.Mode != MoveMode.Float) { Result = MoveResult.Fell; return true; }
        double remaining = (_target - pet.Pos.X) * pet.Facing;
        if (pet.LastMove is MoveResult.Blocked or MoveResult.Wall or MoveResult.Edge or MoveResult.Bumped && Result == MoveResult.None)
        {
            Result = pet.LastMove;
            _stopRequested = true;
        }
        if (remaining <= 0 && Result == MoveResult.None)
        {
            Result = MoveResult.Arrived;
            _stopRequested = true;
        }
        if (_stopRequested) pet.Motor = Motor.None;

        if (pet.Def.Movement.Mode == MoveMode.Hop)
        {
            bool boundary = pet.Anim.LoopCount != _lastLoop || pet.Anim.Current != _clip;
            _lastLoop = pet.Anim.LoopCount;
            if (boundary)
            {
                if (!_stopRequested && remaining < _hopDist * 0.5)
                {
                    Result = MoveResult.Arrived;
                    _stopRequested = true;
                }
                if (_stopRequested) return true;
            }
            return _t > 30; // 保險：不會永遠卡住
        }

        // slide：預留煞車距離
        if (!_stopRequested)
        {
            double v = Math.Abs(pet.Vel.X);
            double decel = Math.Max(1, pet.Def.Movement.Accel * pet.Scale * 1.5);
            if (remaining <= v * v / (2 * decel) + 1) { Result = MoveResult.Arrived; _stopRequested = true; pet.Motor = Motor.None; }
        }
        return (_stopRequested && Math.Abs(pet.Vel.X) < 2 * pet.Scale) || _t > 30;
    }

    public override void End(Pet pet) => pet.Motor = Motor.None;
}

/// <summary>漂浮型寵物移動到某個點。</summary>
public sealed class FloatTo : Step
{
    private readonly Vec2 _target;
    private readonly double _speedMul;
    private readonly string _clip;
    private double _t;

    public FloatTo(Vec2 target, double speedMul = 1, string clip = "walk")
    {
        _target = target;
        _speedMul = speedMul;
        _clip = clip;
    }

    public override void Begin(Pet pet)
    {
        if (pet.Def.Clip(_clip) is { } c) pet.Anim.Play(c);
        int dir = Math.Sign(_target.X - pet.Pos.X);
        if (dir != 0) pet.Facing = dir;
        pet.Motor = new Motor(MotorKind.FloatTo, _target.X, _target, _speedMul, true);
        pet.LastMove = MoveResult.None;
    }

    public override bool Update(Pet pet, double dt)
    {
        _t += dt;
        // Edge = 被打字的地方或活動範圍擋住
        return (pet.Pos - _target).Length < 3 * pet.Scale || pet.LastMove == MoveResult.Edge || _t > 25;
    }

    public override void End(Pet pet) => pet.Motor = Motor.None;
}

/// <summary>拋物線跳到目標點（含預備、空中、落地）。</summary>
public sealed class JumpTo : Step
{
    private readonly Vec2 _target;
    private readonly bool _super;
    private readonly double? _clearance;
    private int _phase; // 0 預備 1 空中 2 落地
    private Vec2 _vel;
    private double _t;
    public bool Failed { get; private set; }
    public Platform? LandedOn { get; private set; }

    /// <param name="clearance">弧線最高點要比起點、終點中較高者再高多少（世界像素）；null = 用 movement.jumpClearance。</param>
    public JumpTo(Vec2 target, bool superJump = false, double? clearance = null)
    {
        _target = target;
        _super = superJump;
        _clearance = clearance;
    }

    public static Vec2? Solve(Vec2 from, Vec2 to, double gravity, double clearance)
    {
        if (gravity <= 0) return null;
        double apex = Math.Min(from.Y, to.Y) - clearance;
        double h1 = from.Y - apex, h2 = to.Y - apex;
        if (h1 <= 0 || h2 <= 0) return null;
        double t1 = Math.Sqrt(2 * h1 / gravity), t2 = Math.Sqrt(2 * h2 / gravity);
        return new Vec2((to.X - from.X) / (t1 + t2), -Math.Sqrt(2 * gravity * h1));
    }

    public override void Begin(Pet pet)
    {
        var m = pet.Def.Movement;
        var v = Solve(pet.Pos, _target, m.Gravity * pet.Scale, _clearance ?? m.JumpClearance * pet.Scale);
        if (v == null || !pet.Grounded) { Failed = true; return; }
        _vel = v.Value;
        int dir = Math.Sign(_target.X - pet.Pos.X);
        if (dir != 0) pet.Facing = dir;
        var prep = (_super ? pet.Def.Clip("jump_charge") : null) ?? pet.Def.Clip("jump_prep");
        if (prep != null) pet.Anim.Play(prep, restart: true);
        else Launch(pet);
    }

    private void Launch(Pet pet)
    {
        pet.Launch(_vel);
        _phase = 1;
    }

    public override bool Update(Pet pet, double dt)
    {
        if (Failed) return true;
        _t += dt;
        switch (_phase)
        {
            case 0:
                if (!pet.Grounded) { Failed = true; return true; }
                if (pet.Anim.Finished || (pet.Anim.Current?.Name is not ("jump_prep" or "jump_charge"))) Launch(pet);
                return false;
            case 1:
                if (pet.Grounded) { _phase = 2; LandedOn = pet.Ground; }
                return _t > 8;
            default:
                return !pet.IsLanding;
        }
    }

    public override void End(Pet pet) => pet.JumpOwnedByBehavior = false;
}

/// <summary>瞬間移動（溶解消失 → 在目標出現）。</summary>
public sealed class TeleportTo : Step
{
    private readonly Vec2 _target;
    private int _phase;

    public TeleportTo(Vec2 target) => _target = target;

    public override void Begin(Pet pet)
    {
        if (pet.Def.Clip("teleport_out") is { } c) pet.Anim.Play(c, restart: true);
        else { Arrive(pet); _phase = 2; }
    }

    private void Arrive(Pet pet)
    {
        pet.Warp(_target);
        if (pet.Def.Clip("teleport_in") is { } c) pet.Anim.Play(c, restart: true);
    }

    public override bool Update(Pet pet, double dt)
    {
        if (_phase == 0)
        {
            if (pet.Anim.Finished || pet.Anim.Current?.Name != "teleport_out") { Arrive(pet); _phase = 1; }
            return false;
        }
        return _phase == 2 || pet.Anim.Finished || pet.Anim.Current?.Name != "teleport_in";
    }
}

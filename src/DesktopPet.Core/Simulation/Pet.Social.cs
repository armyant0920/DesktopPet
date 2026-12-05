using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>撞到別的寵物時的反應。</summary>
public enum BumpKind
{
    /// <summary>打招呼：兩隻都開心一下。</summary>
    Greet,
    /// <summary>從對方頭上跳過去。</summary>
    HopOver,
    /// <summary>撞一下：嚇一跳、往後退。</summary>
    Bonk,
}

/// <summary>
/// 寵物和寵物：保持距離（停下來時不疊在一起）、走路撞到有反應、被丟出去撞飛別人、跳下來壓到別人。
/// 一起活動的寵物在 <see cref="World.Pets"/>。
/// </summary>
public sealed partial class Pet
{
    /// <summary>下次可以「挪到旁邊」的時間（找不到位置時不會每一格都重找）。</summary>
    internal double NextMakeRoom;
    private readonly Dictionary<int, double> _bumpPairs = new();
    private double _nextBump;
    private (Pet Other, BumpKind Kind, bool Hard)? _pendingBump;
    private double _crowdedFor;
    private BehaviorConfig? _bumpConfig;

    /// <summary>撞到別的寵物時的設定（brain 的 "bump"）；null = 不會撞（穿過去）。</summary>
    public BehaviorConfig? BumpConfig => _bumpConfig;

    private static BehaviorConfig? BumpConfigOf(PetDefinition def) => def.Brain.FirstOrDefault(b => b.Name == "bump");

    /// <summary>站在地上、別的寵物撞得到的狀態。</summary>
    public bool Standing => Grounded && !Dragged && !Clinging && !Scripted && Def.Movement.Mode != MoveMode.Float;

    /// <summary>腳底在 x 時，和 o 的身體左右重疊多少（以比較窄的那隻為準，0 = 沒碰到、1 = 完全疊在一起）。</summary>
    public double OverlapWith(Pet o, double x)
    {
        double ov = Math.Min(x + HalfWidth, o.Pos.X + o.HalfWidth) - Math.Max(x - HalfWidth, o.Pos.X - o.HalfWidth);
        return ov <= 0 ? 0 : ov / (2 * Math.Min(HalfWidth, o.HalfWidth));
    }

    /// <summary>
    /// 腳底在 x（站在 on 上；null = 目前的平台）時，和哪一隻擠在一起（重疊超過 limit 的最嚴重那隻）。
    /// 被拿著、在空中、抓著牆的寵物不算。漂浮型只和飄在差不多高度的漂浮型比。
    /// </summary>
    public Pet? CrowdedBy(double x, double limit = 0.4, Platform? on = null)
    {
        bool floating = Def.Movement.Mode == MoveMode.Float;
        var ground = on ?? Ground;
        Pet? worst = null;
        double most = limit;
        foreach (var o in World.Pets)
        {
            if (o == this || o.Dragged || o.Scripted || o.Clinging) continue;
            if (floating)
            {
                if (o.Def.Movement.Mode != MoveMode.Float || Math.Abs(o.Pos.Y - Pos.Y) > (BodyHeight + o.BodyHeight) * 0.5) continue;
            }
            else if (!o.Grounded || ground == null || o.Ground != ground) continue;
            double ov = OverlapWith(o, x);
            if (ov > most)
            {
                most = ov;
                worst = o;
            }
        }
        return worst;
    }

    /// <summary>走路的目標會停在別的寵物身上的話，改停在牠旁邊（靠自己這一側）。</summary>
    public double UncrowdedWalkTarget(double target)
    {
        if (Ground == null) return target;
        foreach (var o in World.Pets)
        {
            if (o == this || !o.Standing || o.Ground != Ground || o.Motor.Kind != MotorKind.None) continue;
            if (OverlapWith(o, target) <= 0.3) continue;
            int side = Math.Sign(Pos.X - o.Pos.X);
            if (side == 0) side = -Facing;
            double beside = o.Pos.X + side * (o.HalfWidth + HalfWidth) * 0.85;
            // 只會讓目標變近，不會因此往回走
            return Math.Abs(beside - Pos.X) < Math.Abs(target - Pos.X) && Math.Sign(beside - Pos.X) == Math.Sign(target - Pos.X) ? beside : Pos.X;
        }
        return target;
    }

    /// <summary>附近不擠的位置（從 prefer 那一側開始，一步一步往外找）；找不到 = null。</summary>
    public Vec2? RoomNearby(int prefer)
    {
        bool floating = Def.Movement.Mode == MoveMode.Float;
        var g = Ground;
        if (!floating && g == null) return null;
        var b = World.Bounds;
        double step = HalfWidth * 0.5;
        for (int k = 1; k <= 20; k++)
            for (int i = 0; i < 2; i++)
            {
                int dir = i == 0 ? prefer : -prefer;
                double x = Pos.X + dir * k * step;
                if (x - HalfWidth < b.Left || x + HalfWidth > b.Right) continue;
                if (!floating && (x < g!.Left + HalfWidth * 0.4 || x > g.Right - HalfWidth * 0.4)) continue;
                if (!InArea(x) || WouldBeInTheWay(x, Pos.Y)) continue;
                if (CrowdedBy(x, 0.15) != null) continue;
                if (floating ? SafeFloatTarget(new Vec2(x, Pos.Y)) != new Vec2(x, Pos.Y) : Math.Abs(SafeWalkTarget(x) - x) > 0.5) continue;
                return new Vec2(x, Pos.Y);
            }
        return null;
    }

    /// <summary>
    /// 每一格：發呆時和停著的寵物疊在一起超過一秒，就不等發呆結束，先挪開
    /// （其他時候由大腦挑下一件事之前檢查）。
    /// </summary>
    private void UpdateCrowding(double dt)
    {
        if (Brain.Current is IdleBehavior or EmoteBehavior && Motor.Kind == MotorKind.None && !Asleep && !InTheWay
            && MakeRoomBehavior.ShouldStart(this))
            _crowdedFor += dt;
        else _crowdedFor = 0;
        if (_crowdedFor < 1) return;
        _crowdedFor = 0;
        Brain.Run(this, new MakeRoomBehavior());
    }

    // ───────── 走路撞到 ─────────

    /// <summary>
    /// 走這一步會不會撞上前面的寵物。會的話記下來（這一步不走），這一格結束前開始反應。
    /// 同一對寵物撞過之後一段時間內可以互相穿過；也有機率直接擦身而過（brain.bump.chance）。
    /// </summary>
    private bool TryBump(double nx)
    {
        if (_pendingBump != null) return true;
        if (Motor.Kind != MotorKind.Walk || _bumpConfig is not { } cfg || _time < _nextBump || InTheWay) return false;
        if (Brain.Current is not { Important: false }) return false;
        int dir = Math.Sign(nx - Pos.X);
        if (dir == 0) return false;
        foreach (var o in World.Pets)
        {
            if (o == this || !o.Standing || o.Ground != Ground || o.InTheWay) continue;
            double contact = (HalfWidth + o.HalfWidth) * 0.7;
            double now = (o.Pos.X - Pos.X) * dir, next = (o.Pos.X - nx) * dir;
            if (now < contact || next >= contact) continue; // 不是這一步才碰到
            if (o.Motor.Kind == MotorKind.Walk && o.Facing == dir) continue; // 跟在同方向走的後面
            if (_bumpPairs.TryGetValue(o.Id, out var until) && _time < until) continue;
            bool bump = Rng.Chance(cfg.Num("chance", 0.6));
            _bumpPairs[o.Id] = _time + (bump ? cfg.Num("cooldown", 15) : 6);
            if (!bump) continue;
            bool hard = Motor.SpeedMul >= 2.5; // 衝刺撞上去：一定是撞個正著
            _pendingBump = (o, hard ? BumpKind.Bonk : ChooseBump(o, dir, cfg), hard);
            _nextBump = _time + 4;
            return true;
        }
        return false;
    }

    private BumpKind ChooseBump(Pet o, int dir, BehaviorConfig cfg)
    {
        var weights = cfg.Weights("reactions");
        if (weights.Count == 0) weights = new() { ("greet", 2), ("hopOver", 1.5), ("bonk", 1) };
        var options = new List<(BumpKind Kind, double Weight)>();
        foreach (var (name, w) in weights)
        {
            if (w <= 0) continue;
            switch (name)
            {
                case "greet": options.Add((BumpKind.Greet, w)); break;
                case "bonk": options.Add((BumpKind.Bonk, w)); break;
                case "hopOver" when HopOverSpot(o, dir) != null: options.Add((BumpKind.HopOver, w)); break;
            }
        }
        return options.Count == 0 ? BumpKind.Bonk : Rng.PickWeighted(options, x => x.Weight).Kind;
    }

    /// <summary>從 o 頭上跳過去要落在哪裡、弧線要多高；跳不過去 = null。</summary>
    public (double X, double Clearance)? HopOverSpot(Pet o, int dir)
    {
        var m = Def.Movement;
        var g = Ground;
        if (g == null || m.Mode == MoveMode.Float) return null;
        double clearance = o.BodyHeight * 1.15 + 6 * Scale;
        if (clearance > Math.Max(m.MaxRise, m.SuperRise) * Scale) return null;
        double x = o.Pos.X + dir * (o.HalfWidth + HalfWidth + 4 * Scale);
        if (Math.Abs(x - Pos.X) > m.MaxJumpDistance * Scale) return null;
        if (x < g.Left + HalfWidth * 0.3 || x > g.Right - HalfWidth * 0.3) return null;
        if (x - HalfWidth < World.Bounds.Left || x + HalfWidth > World.Bounds.Right) return null;
        if (!InArea(x) || WouldBeInTheWay(x, Pos.Y)) return null;
        if (CrowdedBy(x, 0.3) is { } c && c != o) return null;
        return (x, clearance);
    }

    /// <summary>這一格撞到了：自己開始反應，也通知被撞的那隻。</summary>
    private void ApplyPendingBump()
    {
        if (_pendingBump is not var (other, kind, hard)) return;
        _pendingBump = null;
        if (Dragged || IsBusyInAir) return;
        Brain.Run(this, new BumpBehavior(other, kind, hard));
        other.BumpedBy(this, kind, hard);
    }

    /// <summary>被走路的寵物撞到：晃一下；有空的話轉頭回應（打招呼就開心、被撞就嚇一跳）。睡著的偶爾會被吵醒。</summary>
    public void BumpedBy(Pet by, BumpKind kind, bool hard = false)
    {
        Rig.AddJiggle(Math.Clamp((hard ? 0.4 : 0.22) * by.Def.Movement.Weight / Math.Max(0.3, Def.Movement.Weight), 0.08, 0.5));
        if (kind != BumpKind.HopOver) Rig.AddSway(Math.Sign(Pos.X - by.Pos.X) * (hard ? 0.4 : 0.2));
        if (Dragged || IsBusyInAir || Clinging || Scripted || ForcedSleep || InTheWay) return;
        if (Asleep)
        {
            if (Rng.Chance(hard ? 0.8 : kind == BumpKind.Bonk ? 0.35 : 0.1))
            {
                Asleep = false;
                AwakeTime = 0;
                Brain.Run(this, new ReactBehavior("woken", "wake", "surprised"));
            }
            return;
        }
        if (Brain.Current is { Important: true }) return;
        if (Math.Sign(by.Pos.X - Pos.X) is var s && s != 0) Facing = s;
        if (kind == BumpKind.Greet) SpawnFx("note");
        Brain.Run(this, new ReactBehavior(kind == BumpKind.Greet ? "greeted" : "bumped", kind == BumpKind.Greet ? "happy" : "surprised"));
    }

    // ───────── 被丟出去撞到、跳下來壓到 ─────────

    /// <summary>
    /// 被丟出去的寵物撞到別的寵物：從旁邊撞上去 = 把牠撞飛、自己彈回來；
    /// 從上面掉在牠頭上 = 像彈簧床一樣彈到旁邊，牠被壓扁一下。
    /// </summary>
    /// <returns>有撞到（速度已經改了）。</returns>
    private bool KnockNeighbors(double nx, double ny)
    {
        if (Vel.Length < 180 * Scale) return false;
        var me = BodyAt(nx, ny).Inflate(-HalfWidth * 0.25, -BodyHeight * 0.15);
        foreach (var o in World.Pets)
        {
            if (o == this || o.Dragged || o.Scripted || o.Clinging) continue;
            if (!me.Intersects(o.BodyAt(o.Pos.X, o.Pos.Y).Inflate(-o.HalfWidth * 0.25, -o.BodyHeight * 0.15))) continue;
            if (_bumpPairs.TryGetValue(o.Id, out var until) && _time < until) continue;
            _bumpPairs[o.Id] = _time + 1.5;
            bool fromAbove = Vel.Y > 0 && Math.Abs(Vel.X) < Vel.Y * 0.6 && o.Standing && Pos.Y < o.Pos.Y - o.BodyHeight * 0.4;
            if (fromAbove)
            {
                o.SquashedBy(this, 0.6);
                int side = Math.Sign(nx - o.Pos.X);
                if (side == 0) side = Rng.Sign();
                Vel = new Vec2(side * Math.Max(Math.Abs(Vel.X), 110 * Scale), -Math.Clamp(Vel.Y * 0.55, 120 * Scale, 420 * Scale));
                Rig.AddJiggle(-0.3); // 被彈起來：拉長
            }
            else
            {
                o.KnockedBy(this, Vel);
                Vel = new Vec2(-Vel.X * 0.3, Math.Min(Vel.Y, 0) * 0.5 - 80 * Scale);
                Rig.AddJiggle(0.35);
            }
            return true;
        }
        return false;
    }

    /// <summary>被飛過來的寵物撞到：往同一個方向飛出去（落地太用力會頭暈）。</summary>
    public void KnockedBy(Pet by, Vec2 v)
    {
        Rig.AddJiggle(0.45);
        SpawnFx("stars");
        if (Dragged || Scripted || Clinging || PreviewMode) return;
        double speed = v.Length / Scale;
        int dir = Math.Sign(v.X) != 0 ? Math.Sign(v.X) : Math.Sign(Pos.X - by.Pos.X);
        double vx = dir * Math.Clamp(Math.Abs(v.X) / Scale * 0.5, 50, 200) * Scale;
        double vy = -Math.Clamp(speed * 0.35, 90, 220) * Scale;
        Asleep = false;
        _bumpPairs[by.Id] = _time + 1.5; // 不要馬上又撞回去
        if (Def.Movement.Mode == MoveMode.Float)
        {
            Brain.Interrupt(this);
            Vel += new Vec2(vx, vy * 0.4);
            if (!ForcedSleep) Brain.Run(this, new ReactBehavior("knocked", "surprised"));
            return;
        }
        Brain.Interrupt(this);
        Grounded = false;
        Ground = null;
        Vel = new Vec2(vx, vy);
        Pos = Pos with { Y = Pos.Y - 0.5 };
        _thrown = true;
        _airInterrupt = true;
        _landing = false;
        JumpOwnedByBehavior = false;
        if (Def.Clip("fall") is { } f) Anim.Play(f, true);
    }

    /// <summary>跳下來落在別的寵物身上：牠被壓扁晃一晃，自己等一下挪開。</summary>
    private void SquashNeighbors(Platform landedOn)
    {
        foreach (var o in World.Pets)
        {
            if (o == this || !o.Standing || o.Ground != landedOn || OverlapWith(o, Pos.X) < 0.5) continue;
            o.SquashedBy(this, 0.4);
            NextMakeRoom = 0;
        }
    }

    /// <summary>被別的寵物壓到（落在身上、從上面彈開）：壓扁晃一晃，有空就嚇一跳；睡著的有時會醒。</summary>
    public void SquashedBy(Pet by, double strength)
    {
        Rig.AddJiggle(Math.Clamp(strength * by.Def.Movement.Weight / Math.Max(0.3, Def.Movement.Weight), 0.2, 0.7));
        if (Dragged || IsBusyInAir || Clinging || Scripted || ForcedSleep || InTheWay) return;
        if (Asleep && !Rng.Chance(strength)) return;
        if (!Asleep && Brain.Current is { Important: true }) return;
        if (Math.Sign(by.Pos.X - Pos.X) is var s && s != 0) Facing = s;
        if (Asleep)
        {
            Asleep = false;
            AwakeTime = 0;
            Brain.Run(this, new ReactBehavior("woken", "wake", "surprised"));
        }
        else Brain.Run(this, new ReactBehavior("squashed", "surprised"));
    }
}

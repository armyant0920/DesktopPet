using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 保持距離：停下來時和別的寵物疊在一起，就挪到旁邊不擠的地方，再轉頭看看對方。
/// 大腦挑下一件事之前會先檢查（<see cref="Brain"/>），不在 brain 裡設定。
/// </summary>
public sealed class MakeRoomBehavior : Behavior
{
    public override string Name => "makeRoom";

    /// <summary>重疊超過這個比例才挪（稍微碰到沒關係，看起來像靠在一起）。</summary>
    public const double Crowded = 0.45;

    public static bool ShouldStart(Pet pet)
    {
        if (pet.Time < pet.NextMakeRoom || pet.World.Pets.Count < 2) return false;
        if (!pet.Grounded && pet.Def.Movement.Mode != MoveMode.Float) return false;
        // 對方也停著（或睡著）才挪；對方正在走過去的話等牠走開
        return pet.CrowdedBy(pet.Pos.X, Crowded) is { } o && (o.Motor.Kind == MotorKind.None || o.Asleep);
    }

    public override IEnumerable<Step> Run(Pet pet)
    {
        pet.NextMakeRoom = pet.Time + 4;
        if (pet.CrowdedBy(pet.Pos.X, Crowded) is not { } other) yield break;
        // 往自己這一側讓開（完全疊在一起時用編號決定，兩隻才不會往同一邊）
        int prefer = Math.Sign(pet.Pos.X - other.Pos.X);
        if (prefer == 0) prefer = pet.Id < other.Id ? -1 : 1;
        if (pet.RoomNearby(prefer) is not { } spot)
        {
            pet.NextMakeRoom = pet.Time + 15; // 附近都擠滿了：先算了
            yield break;
        }
        if (pet.Def.Movement.Mode == MoveMode.Float) yield return new FloatTo(spot, 0.8);
        else yield return new WalkTo(spot.X, 0.8);
        yield return new DoStep(p =>
        {
            if (Math.Sign(other.Pos.X - p.Pos.X) is var s && s != 0) p.Facing = s;
        });
        yield return new IdleStep(pet.Rng.Range(0.6, 1.4));
    }
}

/// <summary>
/// 走路撞到別的寵物（由 <see cref="Pet"/> 在撞到的那一格開始，反應的比重在 brain 的 "bump"）：
/// 打招呼（愛心、開心，退一步）、跳過去、或撞個正著（嚇一跳往後退；衝刺撞上去會頭暈）。
/// </summary>
public sealed class BumpBehavior : Behavior
{
    private readonly BumpKind _kind;
    private readonly bool _hard;

    public BumpBehavior(Pet other, BumpKind kind, bool hard = false)
    {
        Other = other;
        _kind = kind;
        _hard = hard;
    }

    public Pet Other { get; }
    public BumpKind Kind => _kind;
    public override string Name => _kind switch
    {
        BumpKind.Greet => "bump(greet)",
        BumpKind.HopOver => "bump(hopOver)",
        _ => "bump(bonk)",
    };
    public override bool Important => true;

    public override IEnumerable<Step> Run(Pet pet)
    {
        int dir = Math.Sign(Other.Pos.X - pet.Pos.X);
        if (dir == 0) dir = pet.Facing;
        pet.Facing = dir;
        var kind = _kind;

        if (kind == BumpKind.HopOver)
        {
            if (pet.HopOverSpot(Other, dir) is { } spot)
            {
                bool super = spot.Clearance > pet.Def.Movement.MaxRise * pet.Scale;
                var jump = new JumpTo(new Vec2(spot.X, pet.Pos.Y), super, spot.Clearance);
                yield return jump;
                if (!jump.Failed && pet.Grounded && pet.Rng.Chance(0.5) && pet.Def.Clip("happy") != null)
                    yield return new PlayStep("happy");
                yield break;
            }
            kind = BumpKind.Bonk; // 跳不過去（太高、對面沒地方站）：撞個正著
        }

        double back;
        if (kind == BumpKind.Greet)
        {
            pet.Rig.AddJiggle(0.15);
            if (Other.Asleep)
            {
                // 對方在睡覺：小聲地轉身離開
                if (pet.Def.Clip("idle_look") != null) yield return new PlayStep("idle_look");
            }
            else
            {
                pet.SpawnFx("heart");
                if (pet.Def.Clip("happy") != null) yield return new PlayStep("happy");
            }
            back = pet.Rng.Range(16, 40);
        }
        else
        {
            pet.Rig.AddJiggle(_hard ? 0.45 : 0.3);
            pet.Rig.AddSway(-dir * (_hard ? 0.5 : 0.3));
            pet.SpawnFx(_hard ? "stars" : "sweat");
            string clip = _hard && pet.Def.Clip("dizzy") != null ? "dizzy" : "surprised";
            if (pet.Def.Clip(clip) != null) yield return new PlayStep(clip);
            back = pet.Rng.Range(14, 24);
        }

        // 往回退一點，再轉頭看看對方
        double x = pet.SafeWalkTarget(pet.Pos.X - dir * back * pet.Scale);
        if (Math.Abs(x - pet.Pos.X) > 2 * pet.Scale) yield return new WalkTo(x, 0.9);
        yield return new DoStep(p =>
        {
            if (Math.Sign(Other.Pos.X - p.Pos.X) is var s && s != 0) p.Facing = s;
        });
        yield return new IdleStep(pet.Rng.Range(0.4, 1));
    }
}

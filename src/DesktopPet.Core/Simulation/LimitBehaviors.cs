using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 打字時讓路：身體擋到使用者正在打字的地方（<see cref="World.KeepClear"/>）就趕快走（飄）到旁邊，
/// 停下來轉頭看著使用者打字。由 <see cref="Pet"/> 直接打斷目前的行為來開始，不在 brain 裡設定。
/// </summary>
public sealed class MakeWayBehavior : Behavior
{
    public override string Name => "makeWay";
    public override bool KeepsToArea => false;
    public override bool Important => true;

    /// <summary>走過去超過這麼多秒就改用瞬間移動（很慢的寵物、很寬的輸入框）。</summary>
    public const double MaxWalkSeconds = 5;
    public const double Speed = 1.6;

    public override IEnumerable<Step> Run(Pet pet)
    {
        if (pet.World.KeepClear is not { } zone) yield break;
        if (pet.Def.Movement.Mode == MoveMode.Float)
        {
            if (pet.EscapePoint(zone, pet.Pos) is not { } spot) yield break;
            yield return new FloatTo(spot, Speed);
        }
        else
        {
            var g = pet.Ground;
            if (g == null || !pet.Grounded) yield break;
            if (Target(pet, g, zone) is not { } x)
            {
                // 整個平台都在打字的地方（例如一個小圖示）：從比較近的一邊跳下去
                int dir = pet.Pos.X - g.Left < g.Right - pet.Pos.X ? -1 : 1;
                yield return new WalkTo(dir < 0 ? g.Left - pet.HalfWidth * 2 : g.Right + pet.HalfWidth * 2, Speed, allowDrop: true);
                yield break;
            }
            double speed = Math.Max(1, pet.Def.Movement.Speed * pet.Scale * Speed);
            bool far = Math.Abs(x - pet.Pos.X) / speed > MaxWalkSeconds;
            if (!far)
            {
                var walk = new WalkTo(x, Speed);
                yield return walk;
                if (walk.Result == MoveResult.Fell || !pet.Grounded) yield break;
                far = walk.Result == MoveResult.Blocked && pet.InTheWay; // 被圖示擋住了
            }
            if (far && pet.Def.Clip("teleport_out") != null) yield return new TeleportTo(new Vec2(x, g.Top));
        }
        // 讓開了：轉過去看著使用者打字
        if (pet.World.KeepClear is { } z && Math.Sign(z.CenterX - pet.Pos.X) is var s && s != 0) pet.Facing = s;
        yield return new IdleStep(pet.Rng.Range(1, 2));
    }

    /// <summary>同一個平台上、打字範圍左邊或右邊最近的位置（優先選活動範圍裡的）；兩邊都放不下 = null。</summary>
    public static double? Target(Pet pet, Platform g, RectD zone)
    {
        double pad = pet.Rng.Range(4, 10) * pet.Scale;
        double edge = pet.HalfWidth * 0.3;
        double left = zone.Left - pet.HalfWidth - pad, right = zone.Right + pet.HalfWidth + pad;
        double? best = null;
        double bestCost = double.MaxValue;
        foreach (double x in new[] { left, right })
        {
            if (x < g.Left + edge || x > g.Right - edge) continue;
            if (x - pet.HalfWidth < pet.World.Bounds.Left || x + pet.HalfWidth > pet.World.Bounds.Right) continue;
            double cost = Math.Abs(x - pet.Pos.X) + (pet.InArea(x) ? 0 : 4000);
            if (cost < bestCost) { bestCost = cost; best = x; }
        }
        return best;
    }
}

/// <summary>
/// 在活動範圍外面（被丟出去、從圖示上掉下來、剛設定範圍）：走回去；
/// 走不到（在別的平台、別的螢幕）或太遠就瞬間移動。
/// </summary>
public sealed class ReturnToAreaBehavior : Behavior
{
    public override string Name => "backToArea";
    public override bool KeepsToArea => false;
    public override bool Important => true;

    public static bool ShouldStart(Pet pet)
        => pet.ActiveArea is { } a && (pet.Pos.X < a.Min - pet.HalfWidth || pet.Pos.X > a.Max + pet.HalfWidth)
            && (pet.Grounded || pet.Def.Movement.Mode == MoveMode.Float) && pet.Time >= pet.NextAreaReturn;

    public override IEnumerable<Step> Run(Pet pet)
    {
        pet.NextAreaReturn = pet.Time + 3;
        if (pet.ActiveArea is not { } a) yield break;
        double margin = Math.Min(pet.HalfWidth * 2, (a.Max - a.Min) * 0.25);
        double x = MathX.ClampOrMiddle(pet.Pos.X, a.Min + margin, a.Max - margin);
        if (pet.Def.Movement.Mode == MoveMode.Float)
        {
            yield return new FloatTo(pet.SafeFloatTarget(new Vec2(x, pet.Pos.Y)), 1.3);
            yield break;
        }
        var g = pet.Ground;
        if (g == null) yield break;
        double speed = Math.Max(1, pet.Def.Movement.Speed * pet.Scale * 1.3);
        bool onThisPlatform = x >= g.Left + pet.HalfWidth * 0.3 && x <= g.Right - pet.HalfWidth * 0.3;
        if (onThisPlatform && Math.Abs(x - pet.Pos.X) / speed < 8)
        {
            var walk = new WalkTo(pet.SafeWalkTarget(x), 1.3);
            yield return walk;
            if (walk.Result == MoveResult.Arrived || !pet.Grounded || pet.InArea(pet.Pos.X)) yield break;
        }
        else if (!onThisPlatform && g.Kind != PlatformKind.Floor)
        {
            // 站在圖示或視窗上：往範圍那邊跳下去，落地後再走
            int dir = Math.Sign(x - pet.Pos.X);
            double edgeX = dir > 0 ? g.Right + pet.HalfWidth * 2 : g.Left - pet.HalfWidth * 2;
            if (Math.Abs(edgeX - pet.Pos.X) / speed < 6)
            {
                pet.NextAreaReturn = pet.Time + 0.5;
                yield return new WalkTo(edgeX, 1.3, allowDrop: true);
                yield break;
            }
        }
        // 用魔法回去：範圍裡（不擋到打字）的地板
        var floor = pet.World.NearestFloor(x);
        if (!floor.CoversX(x) || pet.WouldBeInTheWay(x, floor.Top) || pet.Def.Clip("teleport_out") == null) yield break;
        yield return new TeleportTo(new Vec2(x, floor.Top));
        yield return new IdleStep(pet.Rng.Range(0.8, 1.6));
    }
}

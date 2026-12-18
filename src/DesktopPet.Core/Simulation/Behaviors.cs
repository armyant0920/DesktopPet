using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 行為（寵物的「念頭」）。新增行為：繼承 Behavior、實作 Run()，再到 BehaviorRegistry 註冊名稱，
/// 寵物的 pet.json 就能在 "brain" 中使用。
/// </summary>
public abstract class Behavior
{
    public BehaviorConfig Config { get; init; } = new();
    public virtual string Name => Config.Name;
    public virtual bool CanStart(Pet pet) => true;
    /// <summary>走路時不走出活動範圍（回到範圍、讓路、回家這類行為是 false）。</summary>
    public virtual bool KeepsToArea => true;
    /// <summary>
    /// 重要的事（讓路、回家、被摸、抓著牆…）：做這些事時不會因為撞到別的寵物而停下來，
    /// 被撞到也只晃一下、不會轉頭回應。
    /// </summary>
    public virtual bool Important => false;
    public abstract IEnumerable<Step> Run(Pet pet);
    public virtual void OnStop(Pet pet) { }
}

public static class BehaviorRegistry
{
    private static readonly Dictionary<string, Func<BehaviorConfig, Behavior?>> Factories = new(StringComparer.Ordinal)
    {
        // 只是設定（撞到別的寵物時的反應），不會被隨機挑到
        ["bump"] = _ => null,
        ["idle"] = c => new IdleBehavior { Config = c },
        ["wander"] = c => new WanderBehavior { Config = c },
        ["climb"] = c => new ClimbBehavior { Config = c },
        ["hopDown"] = c => new HopDownBehavior { Config = c },
        ["sleep"] = c => new SleepBehavior { Config = c },
        ["followCursor"] = c => new FollowCursorBehavior { Config = c },
        ["teleport"] = c => new TeleportBehavior { Config = c },
        ["dash"] = c => new DashBehavior { Config = c },
        ["emote"] = c => new EmoteBehavior { Config = c },
        ["climbWindow"] = c => new ClimbWindowBehavior { Config = c },
        ["peekEdge"] = c => new PeekEdgeBehavior { Config = c },
        ["nibble"] = c => new NibbleBehavior { Config = c },
    };

    public static IEnumerable<string> Names => Factories.Keys;
    public static bool Exists(string name) => Factories.ContainsKey(name);
    /// <summary>只是設定、不會被隨機挑到的項目（例如 "bump"）。</summary>
    public static bool IsConfigOnly(string name) => name == "bump";
    public static Behavior? Create(BehaviorConfig c) => Factories.TryGetValue(c.Name, out var f) ? f(c) : null;
    public static void Register(string name, Func<BehaviorConfig, Behavior> factory) => Factories[name] = factory;
}

/// <summary>發呆：播 idle，偶爾穿插小動作（左顧右盼、原地跳…）。</summary>
public sealed class IdleBehavior : Behavior
{
    public override IEnumerable<Step> Run(Pet pet)
    {
        double total = pet.Rng.Range(Config.Range("duration", new Range2(2, 6)));
        var variants = Config.Weights("variants").Where(v => pet.Def.Clip(v.Name) != null).ToList();
        double chance = Config.Num("variantChance", 0.5);
        double t = 0;
        while (t < total)
        {
            double chunk = Math.Min(total - t, pet.Rng.Range(1.2, 2.8));
            yield return new IdleStep(chunk);
            t += chunk;
            if (t < total && variants.Count > 0 && pet.Rng.Chance(chance))
            {
                var v = pet.Rng.PickWeighted(variants, x => x.Weight);
                yield return new PlayStep(v.Name);
            }
        }
    }
}

/// <summary>到處走走。漂浮型會在空中飄移。</summary>
public sealed class WanderBehavior : Behavior
{
    public override bool CanStart(Pet pet) => pet.Def.Movement.Mode == MoveMode.Float || pet.Ground != null;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var dist = Config.Range("distance", new Range2(40, 160));
        double speed = Config.Num("speed", 1);
        if (pet.Def.Movement.Mode == MoveMode.Float)
        {
            var to = pet.PickFloatPoint(pet.Rng.Range(dist) * pet.Scale);
            if (pet.Station is { } home)
            {
                // 住在資料夾裡、在工作視窗上工作：在那個視窗頂邊上方飄來飄去
                var f = home.Frame;
                double lo = f.Left + pet.HalfWidth * 2, hi = Math.Max(lo, f.Right - pet.HalfWidth * 2);
                to = new Vec2(MathX.ClampOrMiddle(to.X, lo, hi),
                    Math.Max(pet.World.Bounds.Top + pet.BodyHeight * 1.5, f.Top - pet.Rng.Range(pet.Def.Movement.FloatHeight) * pet.Scale));
            }
            to = pet.SafeFloatTarget(to);
            if ((to - pet.Pos).Length < pet.Scale * 6) yield break;
            yield return new FloatTo(to, speed);
            yield break;
        }
        var g = pet.Ground;
        if (g == null) yield break;
        double margin = pet.HalfWidth * 0.5;
        double d = pet.Rng.Range(dist) * pet.Scale;
        int dir = pet.Rng.Sign();
        // 靠近邊緣（平台或活動範圍）時傾向往反方向走
        double left = g.Left + margin, right = g.Right - margin;
        if (pet.ActiveArea is { } area)
        {
            left = Math.Max(left, area.Min);
            right = Math.Min(right, area.Max);
        }
        if (pet.Pos.X + dir * d > right && pet.Pos.X - d > left) dir = -1;
        else if (pet.Pos.X + dir * d < left && pet.Pos.X + d < right) dir = 1;
        bool drop = g.Kind != PlatformKind.Floor && pet.Station == null && pet.Rng.Chance(Config.Num("dropChance", 0.25));
        double target = pet.Pos.X + dir * d;
        if (drop)
        {
            target = dir > 0 ? Math.Max(target, g.Right + pet.HalfWidth * 2) : Math.Min(target, g.Left - pet.HalfWidth * 2);
            drop = pet.InArea(target);
        }
        if (!drop) target = MathX.ClampOrMiddle(target, g.Left + margin, g.Right - margin);
        target = pet.SafeWalkTarget(target);
        if (!drop) target = pet.UncrowdedWalkTarget(target); // 不要停在別的寵物身上
        if (Math.Abs(target - pet.Pos.X) < pet.Scale * 6) yield break;

        var walk = new WalkTo(target, speed, allowDrop: drop);
        yield return walk;
        if (walk.Result == MoveResult.Blocked && pet.BlockedBy is { } box && pet.InArea(box.CenterX) && !pet.WouldBeInTheWay(box.CenterX, box.Top)
            && pet.Rng.Chance(Config.Num("jumpOnBump", 0.6)))
        {
            double rise = pet.Pos.Y - box.Top;
            var m = pet.Def.Movement;
            if (rise <= m.SuperRise * pet.Scale)
                yield return new JumpTo(new Vec2(box.CenterX, box.Top), superJump: rise > m.MaxRise * pet.Scale);
        }
    }
}

/// <summary>跳到附近的桌面圖示上（爬上爬下）。</summary>
public sealed class ClimbBehavior : Behavior
{
    private (Platform P, double TakeoffX, double Rise)? Choose(Pet pet)
    {
        var g = pet.Ground;
        if (g == null || !pet.Grounded) return null;
        var m = pet.Def.Movement;
        double maxRise = Math.Max(m.MaxRise, m.SuperRise) * pet.Scale;
        double maxDx = m.MaxJumpDistance * pet.Scale;
        double margin = pet.HalfWidth * 0.4;
        var list = new List<(Platform, double, double)>();
        foreach (var p in pet.World.Platforms)
        {
            if (p.Kind != PlatformKind.Icon || p == g) continue;
            double rise = pet.Pos.Y - p.Top;
            if (rise > maxRise || rise < -400 * pet.Scale) continue;
            if (Math.Abs(rise) < pet.Scale * 2 && Math.Abs(p.CenterX - pet.Pos.X) < pet.HalfWidth) continue;
            double takeoff = MathX.ClampOrMiddle(p.CenterX, g.Left + margin, g.Right - margin);
            if (Math.Abs(p.CenterX - takeoff) > maxDx) continue;
            if (Math.Abs(takeoff - pet.Pos.X) > Config.Num("maxWalk", 220) * pet.Scale) continue;
            if (!pet.InArea(p.CenterX) || pet.WouldBeInTheWay(p.CenterX, p.Top) || pet.SafeWalkTarget(takeoff) != takeoff) continue;
            if (pet.CrowdedBy(p.CenterX, 0.3, p) != null) continue; // 已經有別的寵物站在那裡
            list.Add((p, takeoff, rise));
        }
        if (list.Count == 0) return null;
        return pet.Rng.PickWeighted(list, x => (x.Item3 > 0 ? 2.0 : 1.0) / (1 + Math.Abs(x.Item2 - pet.Pos.X) / (60 * pet.Scale)));
    }

    public override bool CanStart(Pet pet) => pet.Def.Movement.Mode != MoveMode.Float && pet.Station == null && Choose(pet) != null;

    public override IEnumerable<Step> Run(Pet pet)
    {
        if (Choose(pet) is not var (p, takeoff, rise)) yield break;
        if (Math.Abs(takeoff - pet.Pos.X) > pet.Scale * 4)
        {
            var w = new WalkTo(takeoff);
            yield return w;
            if (w.Result is MoveResult.Blocked or MoveResult.Fell or MoveResult.Edge) yield break;
        }
        rise = pet.Pos.Y - p.Top;
        double x = MathX.ClampOrMiddle(pet.ClampToArea(p.CenterX + pet.Rng.Range(-0.25, 0.25) * p.Width), p.Left, p.Right);
        bool super = rise > pet.Def.Movement.MaxRise * pet.Scale;
        yield return new JumpTo(new Vec2(x, p.Top), super);
        yield return new IdleStep(pet.Rng.Range(1, 3));
    }
}

/// <summary>從圖示或視窗上下來。很高的視窗會從角落爬下去。</summary>
public sealed class HopDownBehavior : Behavior
{
    public override bool CanStart(Pet pet)
        => pet.Grounded && pet.Def.Movement.Mode != MoveMode.Float && pet.Station == null
            && pet.Ground?.Kind is PlatformKind.Icon or PlatformKind.Window;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var g = pet.Ground;
        if (g == null) yield break;
        if (g.Window is { } win)
        {
            int side = pet.Rng.Sign();
            // 從活動範圍裡的那一角爬下去
            if (!pet.InArea(side > 0 ? g.Right : g.Left)) side = -side;
            double drop = pet.World.NearestFloor(pet.Pos.X).Top - g.Top;
            bool corner = Math.Abs((side > 0 ? g.Right : g.Left) - (side > 0 ? win.Frame.Right : win.Frame.Left)) < 3
                && pet.World.FindWall(win, side, g.Top + pet.BodyHeight) is { } wall && wall.Top <= g.Top + 2;
            if (corner && pet.InArea(side > 0 ? g.Right : g.Left) && drop > pet.Def.Movement.MaxRise * pet.Scale * 1.5)
            {
                // 太高了：走到角落，抓著側邊爬下去
                var walk = new WalkTo(side > 0 ? g.Right - pet.HalfWidth * 0.3 : g.Left + pet.HalfWidth * 0.3);
                yield return walk;
                if (!pet.Grounded || pet.Ground?.Window != win) yield break;
                yield return new HangAt(side, 0.3);
                if (!pet.Clinging) yield break;
                foreach (var s in ClimbPlanner.Finish(pet, preferUp: false)) yield return s;
                yield break;
            }
        }
        double reach = pet.Def.Movement.MaxJumpDistance * pet.Scale * 0.7;
        for (int tries = 0; tries < 6; tries++)
        {
            int dir = pet.Rng.Sign();
            double x = dir > 0 ? g.Right + pet.Rng.Range(pet.HalfWidth * 1.5, reach) : g.Left - pet.Rng.Range(pet.HalfWidth * 1.5, reach);
            x = MathX.ClampOrMiddle(x, pet.World.Bounds.Left + pet.HalfWidth, pet.World.Bounds.Right - pet.HalfWidth);
            var below = pet.World.PlatformBelow(x, pet.Pos.Y + 2);
            if (below == null || below == g || below.Top <= pet.Pos.Y + 2) continue;
            if (!pet.InArea(x) || pet.WouldBeInTheWay(x, below.Top)) continue;
            yield return new JumpTo(new Vec2(x, below.Top));
            yield break;
        }
    }
}

/// <summary>睡覺。DND（勿擾）模式時會一直睡到解除為止。</summary>
public sealed class SleepBehavior : Behavior
{
    public bool Forced { get; init; }
    public override string Name => Forced ? "sleep(dnd)" : Config.Name;
    public override bool Important => Forced;

    public override bool CanStart(Pet pet)
        => pet.Grounded || pet.Def.Movement.Mode == MoveMode.Float
            ? pet.AwakeTime >= Config.Num("minAwake", 45) && !pet.OnDuty // 有工作在做、在等你時不睡
            : false;

    public override IEnumerable<Step> Run(Pet pet)
    {
        yield return new PlayStep("sleep_start");
        pet.Asleep = true;
        if (Forced)
            yield return new PlayStep("sleep", until: p => !p.ForcedSleep);
        else
            yield return new PlayStep("sleep", pet.Rng.Range(Config.Range("duration", new Range2(15, 40))));
        pet.Asleep = false;
        yield return new PlayStep("wake");
    }

    public override void OnStop(Pet pet) => pet.Asleep = false;
}

/// <summary>追著滑鼠跑一小段。</summary>
public sealed class FollowCursorBehavior : Behavior
{
    private bool CursorNear(Pet pet)
    {
        var w = pet.World;
        if (!w.CursorKnown) return false;
        double range = Config.Num("range", 140) * pet.Scale;
        return Math.Abs(w.Cursor.X - pet.Pos.X) < range && w.Cursor.Y > pet.Pos.Y - range && w.Cursor.Y < pet.Pos.Y + 20 * pet.Scale;
    }

    // 打字時滑鼠常常就停在輸入框上，這時不要跟過去
    public override bool CanStart(Pet pet) => pet.Grounded && pet.Def.Movement.Mode != MoveMode.Float && pet.World.KeepClear == null && CursorNear(pet);

    public override IEnumerable<Step> Run(Pet pet)
    {
        double until = pet.Rng.Range(Config.Range("duration", new Range2(3, 7)));
        double elapsed = 0;
        while (elapsed < until && CursorNear(pet))
        {
            var g = pet.Ground;
            if (g == null) yield break;
            double target = pet.SafeWalkTarget(MathX.ClampOrMiddle(pet.World.Cursor.X, g.Left + pet.HalfWidth * 0.5, g.Right - pet.HalfWidth * 0.5));
            if (Math.Abs(target - pet.Pos.X) < pet.HalfWidth)
            {
                pet.Facing = Math.Sign(pet.World.Cursor.X - pet.Pos.X) is var s && s != 0 ? s : pet.Facing;
                yield return new PlayStep(pet.Def.Clip("happy") != null ? "happy" : "idle");
                yield break;
            }
            double step = Math.Sign(target - pet.Pos.X) * Math.Min(Math.Abs(target - pet.Pos.X), 40 * pet.Scale);
            var w = new WalkTo(pet.Pos.X + step, Config.Num("speed", 1.3));
            yield return w;
            if (w.Result is MoveResult.Blocked or MoveResult.Wall or MoveResult.Edge) yield break;
            elapsed += 0.8;
        }
    }
}

/// <summary>瞬間移動到隨機的圖示或地板上。</summary>
public sealed class TeleportBehavior : Behavior
{
    public override IEnumerable<Step> Run(Pet pet)
    {
        if (pet.Station is { } home)
        {
            if (HomeBehavior.Spot(pet, home) is { } spot)
            {
                yield return new TeleportTo(pet.Def.Movement.Mode == MoveMode.Float
                    ? spot with { Y = spot.Y - pet.Rng.Range(pet.Def.Movement.FloatHeight) * pet.Scale } : spot);
                yield return new IdleStep(pet.Rng.Range(1, 2.5));
            }
            yield break;
        }
        if (Pick(pet) is not { } to) yield break;
        yield return new TeleportTo(to);
        yield return new IdleStep(pet.Rng.Range(1, 2.5));
    }

    /// <summary>隨便挑一個圖示、視窗頂邊或地板（在活動範圍裡、不擋到打字）；試幾次都不行 = null。</summary>
    private Vec2? Pick(Pet pet)
    {
        var w = pet.World;
        var icons = w.Platforms.Where(p => p.Kind is PlatformKind.Icon or PlatformKind.Window && p != pet.Ground && p.Width > pet.HalfWidth * 2).ToList();
        var floors = w.Platforms.Where(p => p.Kind == PlatformKind.Floor).ToList();
        for (int tries = 0; tries < 10; tries++)
        {
            var list = icons.Count > 0 && pet.Rng.Chance(Config.Num("iconChance", 0.6)) ? icons : floors;
            if (list.Count == 0) continue;
            var target = list[pet.Rng.Int(0, list.Count)];
            double margin = Math.Min(pet.HalfWidth, target.Width * 0.3);
            double lo = target.Left + margin, hi = Math.Max(lo, target.Right - margin);
            if (pet.ActiveArea is { } area)
            {
                lo = Math.Max(lo, area.Min);
                hi = Math.Min(hi, area.Max);
                if (hi < lo) continue;
            }
            double x = pet.Rng.Range(lo, hi);
            double y = target.Top;
            if (pet.Def.Movement.Mode == MoveMode.Float) y -= pet.Rng.Range(pet.Def.Movement.FloatHeight) * pet.Scale;
            if (pet.WouldBeInTheWay(x, y)) continue;
            if (pet.Def.Movement.Mode != MoveMode.Float && pet.CrowdedBy(x, 0.3, target) != null) continue;
            return new Vec2(x, y);
        }
        return null;
    }
}

/// <summary>衝刺：用 dash 動畫高速移動一段距離。</summary>
public sealed class DashBehavior : Behavior
{
    public override bool CanStart(Pet pet) => pet.Grounded && pet.Ground != null && pet.Def.Clip("dash") != null;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var g = pet.Ground!;
        double d = pet.Rng.Range(Config.Range("distance", new Range2(60, 160))) * pet.Scale;
        int dir = pet.Rng.Sign();
        double margin = pet.HalfWidth;
        double target = pet.SafeWalkTarget(MathX.ClampOrMiddle(pet.Pos.X + dir * d, g.Left + margin, g.Right - margin));
        if (Math.Abs(target - pet.Pos.X) < 20 * pet.Scale) target = pet.SafeWalkTarget(MathX.ClampOrMiddle(pet.Pos.X - dir * d, g.Left + margin, g.Right - margin));
        if (Math.Abs(target - pet.Pos.X) < 20 * pet.Scale) yield break;
        pet.Facing = Math.Sign(target - pet.Pos.X);
        yield return new PlayStep("dash_prep");
        yield return new WalkTo(target, Config.Num("speed", 4), clip: "dash");
        yield return new PlayStep("dash_stop");
    }
}

/// <summary>播放一個表情動作。</summary>
public sealed class EmoteBehavior : Behavior
{
    public override IEnumerable<Step> Run(Pet pet)
    {
        var list = Config.Weights("clips").Where(c => pet.Def.Clip(c.Name) != null).ToList();
        if (list.Count == 0) yield break;
        var pick = pet.Rng.PickWeighted(list, c => c.Weight);
        yield return new PlayStep(pick.Name);
    }
}

/// <summary>反應：依序播放幾段動畫（被點擊、被叫醒…）。</summary>
public sealed class ReactBehavior : Behavior
{
    private readonly string[] _clips;
    private readonly string _name;
    public ReactBehavior(string name, params string[] clips)
    {
        _name = name;
        _clips = clips;
    }
    public override string Name => _name;

    public override IEnumerable<Step> Run(Pet pet)
    {
        foreach (var c in _clips)
            if (pet.Def.Clip(c) != null) yield return new PlayStep(c);
    }
}

/// <summary>有東西停在身上（拖曳中的檔案）：嚇一跳，然後原地等著，直到被拿走或放下。</summary>
public sealed class AttentionBehavior : Behavior
{
    public override string Name => "attention";
    public override bool Important => true;

    public override IEnumerable<Step> Run(Pet pet)
    {
        if (pet.Def.Clip("surprised") != null) yield return new PlayStep("surprised", until: p => !p.Attention);
        // 保險：最多等 30 秒
        yield return new PlayStep("idle", seconds: 30, until: p => !p.Attention);
    }
}

/// <summary>
/// 被選到（滑鼠停在牠或牠的對話框上、開著牠的右鍵選單或小卡）：停下手邊的事，原地等你，直到你離開。
/// 由 App 用 <see cref="Pet.SetHeld"/> 設定；不嚇一跳、不加特效（和 <see cref="AttentionBehavior"/> 不同）。
/// </summary>
public sealed class HeldBehavior : Behavior
{
    public override string Name => "held";
    public override bool Important => true;

    public override IEnumerable<Step> Run(Pet pet)
    {
        while (pet.Held)
        {
            pet.FaceCursorIfNear();
            yield return new PlayStep("idle", seconds: 1, until: p => !p.Held);
        }
    }
}

/// <summary>被摸摸：一直播 petted 直到滑鼠離開。</summary>
public sealed class PettedBehavior : Behavior
{
    public override string Name => "petted";
    public override bool Important => true;

    public override IEnumerable<Step> Run(Pet pet)
    {
        yield return new PlayStep(pet.Def.Clip("petted") != null ? "petted" : "happy", until: p => !p.BeingPetted);
        if (pet.Def.Clip("happy") != null) yield return new PlayStep("happy");
    }
}

using DesktopPet.Core.Animation;
using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

// ═══════════════════════════════════════════════════════════════════
//  和資料夾視窗互動：爬上視窗側邊、在頂邊探頭、掛在邊緣、啃視窗、回家。
//  步驟（Step）只認得「哪個視窗的哪一側」，每一格重新找牆，
//  所以視窗被移動、縮放、擋住時都跟得上（找不到就掉下去）。
// ═══════════════════════════════════════════════════════════════════

/// <summary>從地上跳上牆（短短一跳，抓住視窗側邊）。</summary>
public sealed class GrabWall : Step
{
    private readonly WindowSurface? _window;
    private readonly int _side;
    private readonly double _grabY;
    private int _phase;
    private double _t, _dur;
    private Vec2 _from;
    public bool Failed { get; private set; }

    public GrabWall(WindowSurface? window, int side, double grabY)
    {
        _window = window;
        _side = side;
        _grabY = grabY;
    }

    private Wall? FindWall(Pet pet) => pet.World.FindWall(_window, _side, _grabY - pet.BodyHeight * 0.5);

    public override void Begin(Pet pet)
    {
        if (!pet.Grounded || FindWall(pet) == null) { Failed = true; return; }
        pet.Facing = -_side;
        // 牆底比一般跳躍高：蓄力大跳
        bool big = pet.Pos.Y - _grabY > pet.Def.Movement.MaxRise * pet.Scale;
        var prep = (big ? pet.Def.Clip("jump_charge") : null) ?? pet.Def.Clip("jump_prep");
        if (prep != null) pet.Anim.Play(prep, restart: true);
        else Jump(pet);
    }

    private void Jump(Pet pet)
    {
        _from = pet.Pos;
        _phase = 1;
        _t = 0;
        double rise = Math.Max(0, pet.Pos.Y - _grabY);
        _dur = Math.Clamp(0.16 + rise / (pet.Scale * 260), 0.18, 0.45);
        pet.BeginScript(_window, _side);
        if (pet.Def.Clip("jump_up") is { } c) pet.Anim.Play(c, restart: true);
    }

    public override bool Update(Pet pet, double dt)
    {
        if (Failed) return true;
        switch (_phase)
        {
            case 0:
                if (!pet.Grounded) { Failed = true; return true; }
                if (pet.Anim.Finished || pet.Anim.Current?.Name is not ("jump_prep" or "jump_charge")) Jump(pet);
                return false;
            case 1:
                _t += dt;
                var wall = FindWall(pet);
                if (wall == null)
                {
                    Failed = true;
                    pet.AbortScript();
                    return true;
                }
                double p = Math.Min(1, _t / _dur);
                double tx = pet.ClingX(wall), ty = pet.ClampOnWall(wall, _grabY);
                double e = 1 - (1 - p) * (1 - p);
                pet.Pos = new Vec2(MathX.Lerp(_from.X, tx, e), MathX.Lerp(_from.Y, ty, e) - Math.Sin(p * Math.PI) * 6 * pet.Scale);
                if (p < 1) return false;
                pet.ClingTo(wall, ty);
                _phase = 2;
                return true;
            default:
                return true;
        }
    }

    public override void End(Pet pet)
    {
        if (_phase == 1) pet.AbortScript();
    }
}

/// <summary>抓著牆往上（或往下）爬到某個高度。往上爬得久的時候偶爾會滑一下。</summary>
public sealed class ClimbTo : Step
{
    private readonly double _targetY;
    private readonly double _speedMul;
    private readonly bool _slips;
    private double _t, _slipT;
    private bool _slipped;
    public bool Fell { get; private set; }

    public ClimbTo(double targetFeetY, double speedMul = 1, bool slips = false)
    {
        _targetY = targetFeetY;
        _speedMul = speedMul;
        _slips = slips;
    }

    public override void Begin(Pet pet)
    {
        if (!pet.Clinging) { Fell = true; return; }
        StartClimbing(pet);
    }

    private void StartClimbing(Pet pet)
    {
        var clip = pet.Def.Clip("climb") ?? pet.Def.Clip("idle");
        if (clip != null) pet.Anim.Play(clip, restart: pet.Anim.Current != clip);
        pet.Motor = new Motor(MotorKind.Climb, 0, new Vec2(pet.Pos.X, _targetY), _speedMul, false);
    }

    public override bool Update(Pet pet, double dt)
    {
        if (!pet.Clinging) { Fell = true; return true; }
        _t += dt;
        double target = pet.ClampOnWall(pet.Wall!, _targetY);
        if (_slipT > 0)
        {
            // 手滑：往下溜一點，冒汗，再繼續爬
            _slipT -= dt;
            pet.Pos = new Vec2(pet.Pos.X, pet.ClampOnWall(pet.Wall!, pet.Pos.Y + 22 * pet.Scale * dt));
            if (_slipT <= 0) StartClimbing(pet);
            return false;
        }
        bool goingUp = target < pet.Pos.Y;
        if (_slips && !_slipped && goingUp && pet.Pos.Y - target > 40 * pet.Scale && _t > 0.8 && pet.Rng.Chance(dt * 0.35))
        {
            _slipped = true;
            _slipT = 0.6;
            pet.Motor = Motor.None;
            if (pet.Def.Clip("hang") is { } hang) pet.Anim.Play(hang, restart: true);
            pet.SpawnFx("sweat");
            return false;
        }
        if (pet.Motor.Kind != MotorKind.Climb) StartClimbing(pet);
        pet.Motor = pet.Motor with { Target = new Vec2(pet.Pos.X, target) };
        return Math.Abs(pet.Pos.Y - target) < 0.5 || _t > 60;
    }

    public override void End(Pet pet)
    {
        if (pet.Motor.Kind == MotorKind.Climb) pet.Motor = Motor.None;
    }
}

/// <summary>從牆的最上面翻上視窗頂邊。</summary>
public sealed class PullUp : Step
{
    private WindowSurface? _window;
    private int _side;
    private double _dx0, _dy0, _t, _len;
    private bool _running;
    public bool Failed { get; private set; }

    private double InsideX(Pet pet, Wall wall) => wall.X - wall.Side * pet.HalfWidth * 1.15;

    public override void Begin(Pet pet)
    {
        var wall = pet.Wall;
        if (wall?.Window == null || pet.World.WindowTop(wall.Window, InsideX(pet, wall)) == null) { Failed = true; return; }
        _window = wall.Window;
        _side = wall.Side;
        _dx0 = pet.Pos.X - wall.X;
        _dy0 = pet.Pos.Y - wall.Top;
        var clip = pet.Def.Clip("pull_up") ?? pet.Def.Clip("jump_up");
        _len = clip != null && !clip.Loop ? Math.Max(0.3, clip.Length / Math.Max(0.1, clip.Rate)) : 0.5;
        if (clip != null) pet.Anim.Play(clip, restart: true);
        pet.BeginScript(_window, _side);
        pet.Facing = -_side;
        _running = true;
    }

    public override bool Update(Pet pet, double dt)
    {
        if (Failed) return true;
        _t += dt;
        var wall = pet.World.FindWall(_window, _side, _window!.Frame.Top + 1);
        if (wall == null)
        {
            Failed = true;
            _running = false;
            pet.AbortScript();
            return true;
        }
        double p = Math.Min(1, _t / _len);
        double sx = wall.X + _dx0, sy = wall.Top + _dy0;
        double ex = InsideX(pet, wall), ey = wall.Top;
        double px = p * p * (3 - 2 * p), py = 1 - (1 - p) * (1 - p);
        pet.Pos = new Vec2(MathX.Lerp(sx, ex, px), MathX.Lerp(sy, ey, py) - Math.Sin(p * Math.PI) * pet.BodyHeight * 0.3);
        if (p < 1) return false;
        _running = false;
        var top = pet.World.WindowTop(_window, ex);
        if (top == null)
        {
            Failed = true;
            pet.AbortScript();
            return true;
        }
        pet.StandOn(top, ex);
        pet.Rig.AddJiggle(0.2);
        return true;
    }

    public override void End(Pet pet)
    {
        if (_running) pet.AbortScript();
    }
}

/// <summary>從視窗頂邊的角落滑下去、用頂端掛在邊緣（晃來晃去）。</summary>
public sealed class HangAt : Step
{
    private readonly int _dir;
    private readonly double _seconds;
    private WindowSurface? _window;
    private Vec2 _from;
    private int _phase;
    private double _t;
    public bool Failed { get; private set; }

    public HangAt(int dir, double seconds)
    {
        _dir = dir;
        _seconds = seconds;
    }

    private double HangY(Pet pet, Wall wall) => wall.Top + pet.BodyHeight * 1.05;

    public override void Begin(Pet pet)
    {
        var g = pet.Ground;
        if (!pet.Grounded || g?.Window == null) { Failed = true; return; }
        _window = g.Window;
        var wall = pet.World.FindWall(_window, _dir, g.Top + pet.BodyHeight);
        if (wall == null || wall.Top > g.Top + 2) { Failed = true; return; }
        _from = pet.Pos;
        pet.BeginScript(_window, _dir);
        pet.Facing = -_dir;
        var clip = pet.Def.Clip("hang") ?? pet.Def.Clip("fall");
        if (clip != null) pet.Anim.Play(clip, restart: true);
        _phase = 1;
    }

    public override bool Update(Pet pet, double dt)
    {
        if (Failed) return true;
        _t += dt;
        if (_phase == 1)
        {
            var wall = pet.World.FindWall(_window, _dir, _window!.Frame.Top + pet.BodyHeight);
            if (wall == null) { Failed = true; pet.AbortScript(); return true; }
            double p = Math.Min(1, _t / 0.22);
            double tx = pet.ClingX(wall), ty = HangY(pet, wall);
            pet.Pos = new Vec2(MathX.Lerp(_from.X, tx, p), MathX.Lerp(_from.Y, ty, p * p));
            if (p < 1) return false;
            pet.ClingTo(wall, ty);
            pet.Facing = -_dir;
            pet.SpawnFx("sweat");
            _phase = 2;
            _t = 0;
            return false;
        }
        return !pet.Clinging || _t >= _seconds;
    }

    public override void End(Pet pet)
    {
        if (_phase == 1) pet.AbortScript();
    }
}

/// <summary>爬到牆底之後下來：下面有地板就站上去，沒有就跳下去。</summary>
public sealed class Dismount : Step
{
    public override void Begin(Pet pet)
    {
        if (!pet.Clinging) return;
        if (pet.World.FindSupport(pet.Pos.X, pet.Pos.Y, 8 * pet.Scale) is { } p && p.Window != pet.ClingWindow)
        {
            pet.StandOn(p, pet.Pos.X);
            if (pet.Def.Clip("land") is { } land) pet.Anim.Play(land, restart: true);
            pet.Rig.AddJiggle(0.15);
        }
        else pet.LetGo(panic: false);
    }

    public override bool Update(Pet pet, double dt) => true;
}

/// <summary>找一面爬得上去的牆，以及爬上去的步驟。</summary>
public static class ClimbPlanner
{
    /// <param name="CanTop">爬到頂可以翻上視窗（頂邊露出來、不是貼著螢幕上緣）。</param>
    public readonly record struct Plan(Wall Wall, double StandX, double GrabY, bool CanTop);

    /// <summary>從目前站的地方，找一面可以走過去、跳上去、一路爬到頂再翻上去的視窗側邊。</summary>
    /// <param name="only">只考慮這個視窗（回家用）；null = 任何視窗。</param>
    /// <param name="needTop">一定要能翻上頂邊（回家）；false = 也可以爬一段再下來。</param>
    public static Plan? Find(Pet pet, WindowSurface? only, double maxWalk, bool needTop = true)
    {
        var g = pet.Ground;
        if (!pet.Grounded || g == null || pet.Def.Movement.Mode == MoveMode.Float) return null;
        // 跳得到的高度：會蓄力大跳的用大跳；再重的寵物也至少跳得到 40 美術像素
        var m = pet.Def.Movement;
        double reach = Math.Max(Math.Max(m.MaxRise * 0.8, m.SuperRise * 0.9), 40) * pet.Scale;
        var b = pet.World.Bounds;
        Plan? best = null;
        double bestD = double.MaxValue;
        foreach (var w in pet.World.Walls)
        {
            if (w.Window == null || (only != null && w.Window != only) || w.Window == g.Window) continue;
            bool canTop = w.Top <= w.Window.Frame.Top + 2 // 上半段沒被擋住
                && pet.World.WindowTop(w.Window, w.X - w.Side * pet.HalfWidth * 1.15) != null;
            if (needTop && !canTop) continue;
            double sx = pet.ClingX(w);
            if (sx < g.Left || sx > g.Right) continue; // 走不到牆邊
            if (sx - pet.HalfWidth < b.Left || sx + pet.HalfWidth > b.Right) continue;
            // 活動範圍外的視窗不爬；爬牆的路線會擋到打字的地方也不爬
            if (!pet.InArea(sx)) continue;
            if (pet.World.KeepClear is { } zone && new RectD(sx - pet.HalfWidth, w.Top - pet.BodyHeight, sx + pet.HalfWidth, g.Top).Intersects(zone)) continue;
            if (w.Bottom < g.Top - reach) continue; // 牆底太高，跳不到
            if (w.Top > g.Top - pet.BodyHeight * 1.5) continue; // 太矮了，不用爬
            double d = Math.Abs(sx - pet.Pos.X);
            if (d > maxWalk || d >= bestD) continue;
            bestD = d;
            best = new Plan(w, sx, Math.Min(g.Top - 1, w.Bottom), canTop);
        }
        return best;
    }

    /// <summary>走到牆邊 → 跳上牆 → 往上爬（偶爾手滑）→ 翻上頂邊。中途失敗就停下來。</summary>
    public static IEnumerable<Step> ClimbUp(Pet pet, Plan plan)
    {
        if (Math.Abs(plan.StandX - pet.Pos.X) > pet.Scale * 3)
        {
            var walk = new WalkTo(plan.StandX);
            yield return walk;
            if (walk.Result is MoveResult.Blocked or MoveResult.Fell or MoveResult.Wall) yield break;
        }
        if (!pet.Grounded) yield break;
        yield return new GrabWall(plan.Wall.Window, plan.Wall.Side, plan.GrabY);
        if (!pet.Clinging) yield break;
        if (plan.CanTop)
        {
            yield return new ClimbTo(pet.Wall!.Top + pet.BodyHeight * 0.4, slips: true);
            if (!pet.Clinging) yield break;
            yield return new PullUp();
            yield break;
        }
        // 頂邊上不去（例如貼齊螢幕上緣的視窗）：爬一段、東張西望，再爬下來
        var wall = pet.Wall!;
        double high = wall.Top + pet.BodyHeight * 1.2, low = Math.Max(high, pet.Pos.Y - pet.BodyHeight * 2);
        yield return new ClimbTo(pet.Rng.Range(high, Math.Max(high, MathX.Lerp(high, low, 0.6))), slips: true);
        if (!pet.Clinging) yield break;
        if (pet.Def.Clip("idle_look") != null) yield return new PlayStep("idle_look");
        if (!pet.Clinging) yield break;
        yield return new ClimbTo(pet.Wall!.Bottom);
        if (pet.Clinging) yield return new Dismount();
    }

    /// <summary>抓著牆時：翻上去（翻得上去的話）或爬下來。</summary>
    public static IEnumerable<Step> Finish(Pet pet, bool preferUp)
    {
        var wall = pet.Wall;
        if (wall?.Window == null) yield break;
        bool canTop = wall.Top <= wall.Window.Frame.Top + 2
            && pet.World.WindowTop(wall.Window, wall.X - wall.Side * pet.HalfWidth * 1.15) != null;
        if (canTop && preferUp)
        {
            yield return new ClimbTo(wall.Top + pet.BodyHeight * 0.4);
            if (pet.Clinging) yield return new PullUp();
        }
        else
        {
            yield return new ClimbTo(wall.Bottom);
            if (pet.Clinging) yield return new Dismount();
        }
    }
}

/// <summary>爬上資料夾視窗：走到視窗旁邊，努力爬上側邊，翻到標題列上。</summary>
public sealed class ClimbWindowBehavior : Behavior
{
    private ClimbPlanner.Plan? Plan(Pet pet) => ClimbPlanner.Find(pet, null, Config.Num("maxWalk", 260) * pet.Scale, needTop: false);

    public override bool CanStart(Pet pet) => pet.Station == null && pet.Grounded && Plan(pet) != null;

    public override IEnumerable<Step> Run(Pet pet)
    {
        if (Plan(pet) is not { } plan) yield break;
        foreach (var s in ClimbPlanner.ClimbUp(pet, plan)) yield return s;
        if (pet.Grounded && pet.Ground?.Window != null)
        {
            if (pet.Def.Clip("happy") != null && pet.Rng.Chance(0.5)) yield return new PlayStep("happy");
            yield return new IdleStep(pet.Rng.Range(1, 2.5));
        }
    }
}

/// <summary>走到視窗頂邊的盡頭往下看：嚇到退回來、滑下去掛在邊緣（再爬回來或掉下去），或直接掉下去。</summary>
public sealed class PeekEdgeBehavior : Behavior
{
    public override bool CanStart(Pet pet)
        => pet.Grounded && pet.Ground is { Kind: PlatformKind.Window } g && g.Width > pet.HalfWidth * 3
            && pet.Def.Movement.Mode != MoveMode.Float;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var g = pet.Ground!;
        var win = g.Window!;
        int dir = pet.Rng.Sign();
        double edgeX = dir > 0 ? g.Right - pet.HalfWidth * 0.3 : g.Left + pet.HalfWidth * 0.3;
        yield return new WalkTo(edgeX, Config.Num("speed", 0.8));
        if (!pet.Grounded || pet.Ground?.Window != win) yield break;
        pet.Facing = dir;
        g = pet.Ground!;
        // 一跳一跳走的寵物會停在離邊緣半跳的地方
        double hop = pet.Def.Clip("walk") is { } walkClip && pet.Def.Movement.Mode == MoveMode.Hop
            ? pet.Def.Movement.Speed * pet.Scale * AnimationPlayer.DriveIntegral(walkClip) * 0.6 : 0;
        bool atEnd = Math.Abs(pet.Pos.X - (dir > 0 ? g.Right : g.Left)) < Math.Max(pet.HalfWidth * 1.2, hop + pet.HalfWidth * 0.3);
        if (!atEnd) yield break;
        if (pet.Def.Clip("edge_peek") != null) yield return new PlayStep("edge_peek");
        if (!pet.Grounded) yield break;

        // 角落外面是視窗側邊（不是被別的視窗擋住的地方）：可以掛在邊緣
        bool corner = Math.Abs((dir > 0 ? g.Right : g.Left) - (dir > 0 ? win.Frame.Right : win.Frame.Left)) < 3
            && pet.World.FindWall(win, dir, g.Top + pet.BodyHeight) is { } wall && wall.Top <= g.Top + 2;
        double r = pet.Rng.Next();
        double safe = Config.Num("backOff", 0.4), hang = Config.Num("hang", 0.45);
        if (r < safe)
        {
            // 好險！退回來
            if (pet.Def.Clip("surprised") != null) yield return new PlayStep("surprised");
            yield return new WalkTo(pet.Pos.X - dir * 28 * pet.Scale, 1.2);
            yield break;
        }
        if (pet.Def.Clip("edge_panic") != null) yield return new PlayStep("edge_panic");
        if (!pet.Grounded) yield break;
        if (corner && r < safe + hang)
        {
            yield return new HangAt(dir, pet.Rng.Range(1.2, 3.2));
            if (!pet.Clinging) yield break;
            if (pet.Rng.Chance(Config.Num("rescue", 0.6)))
            {
                // 努力爬回來
                yield return new PullUp();
                if (pet.Grounded && pet.Def.Clip("happy") != null) yield return new PlayStep("happy");
            }
            else pet.LetGo(panic: true);
            yield break;
        }
        pet.TumbleOff(dir);
    }
}

/// <summary>在視窗頂邊（常常是角落）啃視窗，掉下碎屑。</summary>
public sealed class NibbleBehavior : Behavior
{
    public override bool CanStart(Pet pet)
        => pet.Grounded && pet.Ground?.Kind == PlatformKind.Window && pet.Def.Clip("nibble") != null
            && pet.Def.Movement.Mode != MoveMode.Float;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var g = pet.Ground!;
        if (pet.Rng.Chance(Config.Num("cornerChance", 0.6)) && g.Width > pet.HalfWidth * 3)
        {
            int dir = pet.Rng.Sign();
            double x = dir > 0 ? g.Right - pet.HalfWidth * 0.9 : g.Left + pet.HalfWidth * 0.9;
            yield return new WalkTo(x, 0.9);
            if (!pet.Grounded || pet.Ground?.Kind != PlatformKind.Window) yield break;
            pet.Facing = dir;
        }
        yield return new PlayStep("nibble", pet.Rng.Range(Config.Range("duration", new Range2(1.8, 4))));
        if (pet.Def.Clip("happy") != null && pet.Rng.Chance(0.4)) yield return new PlayStep("happy");
    }
}

/// <summary>
/// 不在該待的視窗（<see cref="Pet.Station"/>）上：住在資料夾裡的寵物不在家（掉下去了、家被移走）、
/// 工作中的寵物還沒到工作的視窗上。爬過去，爬不上去就瞬間移動過去。
/// </summary>
/// <summary>
/// 住在資料夾裡、出來叫你的寵物（家沒開著）看過之後回家：開心一下，「啵」一聲消失（teleport_out），
/// 然後 <see cref="Pet.LeftForHome"/> = true，App 把視窗藏起來。消失之後停在最後一格，不會又冒出來。
/// </summary>
public sealed class LeaveForHomeBehavior : Behavior
{
    public override string Name => "leaveForHome";
    public override bool Important => true;

    public override IEnumerable<Step> Run(Pet pet)
    {
        if (pet.Def.Clip("happy") != null) yield return new PlayStep("happy");
        if (pet.Def.Clip("teleport_out") != null) yield return new PlayStep("teleport_out");
        yield return new DoStep(p => p.LeftForHome = true);
        yield return new HoldStep(10);
    }
}

/// <summary>什麼都不做，動畫停在現在這一格（例如消失之後）。</summary>
public sealed class HoldStep : Step
{
    private readonly double _seconds;
    private double _t;
    public HoldStep(double seconds) => _seconds = seconds;
    public override bool Update(Pet pet, double dt) => (_t += dt) >= _seconds;
}

public sealed class HomeBehavior : Behavior
{
    private bool _work;
    public override string Name => _work ? "toWork" : "home";
    public override bool Important => true;

    public static HomeBehavior For(Pet pet) => new() { _work = !pet.IsResident };

    public static bool ShouldStart(Pet pet)
        => pet.Station is { } st && !pet.AtStation()
            && (pet.Grounded || pet.Def.Movement.Mode == MoveMode.Float)
            && (pet.Def.Movement.Mode == MoveMode.Float || HasSpot(pet, st));

    public override IEnumerable<Step> Run(Pet pet)
    {
        var home = pet.Station;
        if (home == null) yield break;
        var f = home.Frame;
        if (pet.Def.Movement.Mode == MoveMode.Float)
        {
            double x = MathX.ClampOrMiddle(pet.Pos.X, f.Left + pet.HalfWidth * 2, Math.Max(f.Left + pet.HalfWidth * 2, f.Right - pet.HalfWidth * 2));
            double y = Math.Max(pet.World.Bounds.Top + pet.BodyHeight * 1.5, f.Top - pet.Rng.Range(pet.Def.Movement.FloatHeight) * pet.Scale);
            yield return new FloatTo(new Vec2(x, y), 1.3);
            yield break;
        }
        if (ClimbPlanner.Find(pet, home, pet.World.Bounds.Width) is { } plan)
        {
            foreach (var s in ClimbPlanner.ClimbUp(pet, plan)) yield return s;
            if (pet.AtStation() || !pet.Grounded) yield break;
        }
        // 爬不上去（家在半空中、側邊被擋住…）：用魔法回家
        if (Spot(pet, home) is { } spot) yield return new TeleportTo(spot);
    }

    /// <summary>家裡離 x 最近、可以站的位置（例如把寵物放進資料夾視窗時，放在滑鼠正上方的頂邊）。</summary>
    public static Vec2? SpotNear(Pet pet, WindowSurface home, double x)
    {
        Platform? best = null;
        double bestD = double.MaxValue;
        foreach (var p in pet.World.Platforms)
        {
            if (p.Window != home || p.Width <= pet.HalfWidth * 2) continue;
            double d = x < p.Left ? p.Left - x : x > p.Right ? x - p.Right : 0;
            if (d < bestD) { bestD = d; best = p; }
        }
        if (best == null) return Spot(pet, home);
        return new Vec2(MathX.ClampOrMiddle(x, best.Left + pet.HalfWidth, best.Right - pet.HalfWidth), best.Top);
    }

    /// <summary>那個視窗上有沒有可以站的地方（頂邊整個被別的視窗擋住時沒有）。</summary>
    public static bool HasSpot(Pet pet, WindowSurface home)
    {
        foreach (var p in pet.World.Platforms)
            if (p.Window == home && p.Width > pet.HalfWidth * 2) return true;
        var f = home.Frame;
        var floor = pet.World.NearestFloor(f.CenterX);
        return floor.Top >= f.Top && floor.Top <= f.Bottom + 4
            && Math.Min(f.Right, floor.Right) - Math.Max(f.Left, floor.Left) > pet.HalfWidth * 2;
    }

    /// <summary>家裡隨便一個可以站的位置。</summary>
    public static Vec2? Spot(Pet pet, WindowSurface home)
    {
        var tops = pet.World.Platforms.Where(p => p.Window == home && p.Width > pet.HalfWidth * 2).ToList();
        if (tops.Count > 0)
        {
            var p = tops[pet.Rng.Int(0, tops.Count)];
            return new Vec2(pet.Rng.Range(p.Left + pet.HalfWidth, p.Right - pet.HalfWidth), p.Top);
        }
        // 最大化的視窗：站在它下緣的地板上
        var f = home.Frame;
        var floor = pet.World.NearestFloor(f.CenterX);
        if (floor.Top >= f.Top && floor.Top <= f.Bottom + 4)
        {
            double l = Math.Max(f.Left, floor.Left) + pet.HalfWidth, r = Math.Min(f.Right, floor.Right) - pet.HalfWidth;
            if (r > l) return new Vec2(pet.Rng.Range(l, r), floor.Top);
        }
        return null;
    }
}

/// <summary>抓著牆、但沒有在做什麼事（例如被打斷）：翻上去或爬下來，不會一直掛著。</summary>
public sealed class HoldOnBehavior : Behavior
{
    public override string Name => "holdOn";
    public override bool Important => true;

    public override IEnumerable<Step> Run(Pet pet)
    {
        bool up = pet.Station is { } st ? pet.ClingWindow == st : pet.Rng.Chance(0.6);
        foreach (var s in ClimbPlanner.Finish(pet, up)) yield return s;
    }
}

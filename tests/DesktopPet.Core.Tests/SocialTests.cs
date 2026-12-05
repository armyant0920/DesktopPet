using DesktopPet.Core.Definitions;
using DesktopPet.Core.Editing;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Core.Tests;

/// <summary>寵物和寵物：保持距離、走路撞到、被丟過去撞飛、掉在頭上彈開。</summary>
public class SocialTests
{
    private const double Dt = 1 / 30.0;

    /// <summary>撞到時一定有反應、只用指定的反應（測試用的品種）。</summary>
    private static PetLibrary Bumpy(string from, string reaction, double chance = 1)
    {
        string Weight(string r) => r == reaction ? "1" : "0";
        return PetLibrary.Load(TestUtil.RepoPets, TestUtil.TempPets(("bumpy",
            $$"""{ "extends": "{{from}}", "name": "撞撞", "brain": { "bump": { "chance": {{chance}}, "reactions": { "greet": {{Weight("greet")}}, "hopOver": {{Weight("hopOver")}}, "bonk": {{Weight("bonk")}} } } } }""")));
    }

    private static World MakeWorld() => World.SingleScreen(1280, 720, 40);

    private static Pet Add(World world, PetDefinition def, double x, int seed, List<Pet> pets)
    {
        var p = new Pet(def, world, 2, seed);
        p.PlaceOnFloor(x);
        pets.Add(p);
        world.SetPets(pets);
        return p;
    }

    private static void Run(IEnumerable<Pet> pets, double seconds, Action<double>? each = null)
    {
        var list = pets.ToList();
        for (double t = 0; t < seconds; t += Dt)
        {
            foreach (var p in list)
            {
                p.Update(Dt);
                Assert.True(MathX.IsFinite(p.Pos.X) && MathX.IsFinite(p.Pos.Y), $"NaN：{p}");
            }
            each?.Invoke(t);
        }
    }

    /// <summary>走到某個位置（一般的事，撞到會停）。</summary>
    private sealed class Walk(double x, double speed = 1, bool important = false) : Behavior
    {
        public override string Name => "testWalk";
        public override bool Important => important;
        public override IEnumerable<Step> Run(Pet pet) { yield return new WalkTo(x, speed); }
    }

    /// <summary>原地待著不動。</summary>
    private sealed class Hold(double seconds) : Behavior
    {
        public override string Name => "testHold";
        public override IEnumerable<Step> Run(Pet pet) { yield return new IdleStep(seconds); }
    }

    private sealed class Jump(Vec2 to) : Behavior
    {
        public override string Name => "testJump";
        public override IEnumerable<Step> Run(Pet pet) { yield return new JumpTo(to); }
    }

    // ───────── 走路撞到 ─────────

    [Fact]
    public void WalkingIntoAStillPetStopsAndGreets()
    {
        var lib = Bumpy("bobo", "greet");
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, lib.Get("bumpy")!, 400, 1, pets);
        var b = Add(world, lib.Get("bobo")!, 560, 2, pets);
        a.Brain.Run(a, new Walk(900));
        b.Brain.Run(b, new Hold(30));
        var names = new HashSet<string>();
        Run(pets, 4, _ =>
        {
            names.Add(a.Brain.CurrentName ?? "");
            names.Add(b.Brain.CurrentName ?? "");
            Assert.True(a.Pos.X < b.Pos.X, $"穿過去了：{a.Pos.X:0} {b.Pos.X:0}");
        });
        Assert.Contains("bump(greet)", names);
        Assert.Contains("greeted", names);
    }

    [Fact]
    public void HopOverJumpsToTheOtherSide()
    {
        var lib = Bumpy("spark", "hopOver");
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, lib.Get("bumpy")!, 400, 1, pets);
        var b = Add(world, lib.Get("mochi")!, 560, 2, pets);
        a.Brain.Run(a, new Walk(900));
        b.Brain.Run(b, new Hold(30));
        bool hopped = false;
        Run(pets, 5, _ =>
        {
            hopped |= a.Brain.CurrentName == "bump(hopOver)" && !a.Grounded;
            // 在地上的時候不會穿過對方的身體
            if (a.Grounded) Assert.True(a.OverlapWith(b, a.Pos.X) < 0.6, $"疊在一起：{a.Pos.X:0} {b.Pos.X:0}");
        });
        Assert.True(hopped);
        Assert.True(a.Pos.X > b.Pos.X + b.HalfWidth, $"沒有跳到另一邊：{a.Pos.X:0}");
        Assert.True(a.Grounded);
    }

    [Fact]
    public void HopOverNeedsHeightAndSomewhereToLand()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var spark = Add(world, TestUtil.Library.Get("spark")!, 560, 1, pets);
        var mochi = Add(world, TestUtil.Library.Get("mochi")!, 640, 2, pets);
        Assert.NotNull(spark.HopOverSpot(mochi, 1));
        // 對面在活動範圍外：跳不過去
        spark.Area = new Range2(300, 650);
        Assert.Null(spark.HopOverSpot(mochi, 1));
        // 一隻不會跳的（跳躍高度 0）也跳不過去
        var flat = PetLibrary.Load(TestUtil.RepoPets, TestUtil.TempPets(("flat",
            """{ "extends": "bobo", "name": "扁扁", "movement": { "maxRise": 0, "superRise": 0 } }"""))).Get("flat")!;
        var f = Add(world, flat, 560, 3, pets);
        Assert.Null(f.HopOverSpot(mochi, 1));
    }

    [Fact]
    public void HopOverFallsBackToBonkWhenThereIsNowhereToLand()
    {
        var lib = Bumpy("bobo", "hopOver");
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, lib.Get("bumpy")!, 500, 1, pets);
        var b = Add(world, lib.Get("mochi")!, 600, 2, pets);
        a.Area = new Range2(300, 660); // 對面落地的地方在範圍外
        a.Brain.Run(a, new Walk(650));
        b.Brain.Run(b, new Hold(30));
        var names = new HashSet<string>();
        Run(pets, 6, _ => names.Add(a.Brain.CurrentName ?? ""));
        Assert.Contains("bump(bonk)", names);
        Assert.DoesNotContain("bump(hopOver)", names);
        Assert.True(a.Pos.X < b.Pos.X);
    }

    [Fact]
    public void DashingIntoAPetIsAlwaysABonk()
    {
        var lib = Bumpy("bobo", "greet");
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, lib.Get("bumpy")!, 300, 1, pets);
        var b = Add(world, lib.Get("bobo")!, 560, 2, pets);
        a.Brain.Run(a, new Walk(900, 4.5));
        b.Brain.Run(b, new Hold(30));
        var names = new HashSet<string>();
        Run(pets, 3, _ => { names.Add(a.Brain.CurrentName ?? ""); names.Add(b.Brain.CurrentName ?? ""); });
        Assert.Contains("bump(bonk)", names);
        Assert.Contains("bumped", names);
    }

    [Fact]
    public void NoChanceOrImportantBusinessWalksRightPast()
    {
        // chance 0：擦身而過
        var lib = Bumpy("bobo", "bonk", chance: 0);
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, lib.Get("bumpy")!, 400, 1, pets);
        var b = Add(world, lib.Get("bobo")!, 560, 2, pets);
        a.Brain.Run(a, new Walk(800));
        b.Brain.Run(b, new Hold(30));
        Run(pets, 15);
        Assert.True(a.Pos.X > 790, $"沒有走過去：{a.Pos.X:0}");

        // 重要的事（讓路、回家…）：不停下來
        var lib2 = Bumpy("bobo", "bonk");
        world = MakeWorld();
        pets = new List<Pet>();
        a = Add(world, lib2.Get("bumpy")!, 400, 1, pets);
        b = Add(world, lib2.Get("bobo")!, 560, 2, pets);
        a.Brain.Run(a, new Walk(800, important: true));
        b.Brain.Run(b, new Hold(30));
        Run(pets, 15);
        Assert.True(a.Pos.X > 790, $"重要的事被打斷了：{a.Pos.X:0}");
    }

    [Fact]
    public void SamePairDoesNotBumpAgainRightAway()
    {
        var lib = Bumpy("bobo", "bonk");
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, lib.Get("bumpy")!, 400, 1, pets);
        var b = Add(world, lib.Get("bobo")!, 560, 2, pets);
        b.Brain.Run(b, new Hold(60));
        int bumps = 0;
        string? last = null;
        Run(pets, 10, _ =>
        {
            if (a.Brain.CurrentName == "bump(bonk)" && last != "bump(bonk)") bumps++;
            last = a.Brain.CurrentName;
            // 撞完一直往前走
            if (a.Brain.Current is null or IdleBehavior or WanderBehavior) a.Brain.Run(a, new Walk(900));
        });
        Assert.Equal(1, bumps);
        Assert.True(a.Pos.X > b.Pos.X, "冷卻時間內應該可以穿過去");
    }

    // ───────── 保持距離 ─────────

    [Fact]
    public void PetsStandingOnTopOfEachOtherSpreadOut()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        foreach (var (id, i) in new[] { "bobo", "mochi", "sprout" }.Select((id, i) => (id, i)))
            Add(world, TestUtil.Library.Get(id)!, 640 + i, 10 + i, pets);
        int samples = 0, crowded = 0;
        Run(pets, 40, t =>
        {
            if (t < 6) return;
            samples++;
            foreach (var p in pets)
                foreach (var o in pets)
                    if (p.Id < o.Id && p.Grounded && o.Grounded && p.Motor.Kind == MotorKind.None && o.Motor.Kind == MotorKind.None
                        && p.Ground == o.Ground && p.OverlapWith(o, p.Pos.X) > 0.6)
                    {
                        crowded++;
                        return;
                    }
        });
        Assert.True(crowded < samples * 0.15, $"停著擠在一起的時間太多：{crowded}/{samples}");
    }

    [Fact]
    public void WanderStopsBesideAStillPetInsteadOfOnIt()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, TestUtil.Library.Get("bobo")!, 400, 1, pets);
        var b = Add(world, TestUtil.Library.Get("mochi")!, 600, 2, pets);
        double x = a.UncrowdedWalkTarget(600);
        Assert.True(x < 600 - (a.HalfWidth + b.HalfWidth) * 0.8, $"{x:0}");
        Assert.True(x > 400);
        // 目標在對方後面很遠：照走（中間可能撞到）
        Assert.Equal(900, a.UncrowdedWalkTarget(900));
    }

    [Fact]
    public void RoomNearbyRespectsTheActivityArea()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, TestUtil.Library.Get("bobo")!, 640, 1, pets);
        Add(world, TestUtil.Library.Get("bobo")!, 640, 2, pets);
        a.Area = new Range2(600, 700);
        var spot = a.RoomNearby(1);
        Assert.NotNull(spot);
        Assert.InRange(spot!.Value.X, 600, 700);
        // 範圍裡只放得下兩隻，右邊又有一隻：沒地方挪
        Add(world, TestUtil.Library.Get("bobo")!, 700, 3, pets);
        a.Area = new Range2(598, 702);
        Assert.Null(a.RoomNearby(1));
    }

    // ───────── 丟過去、掉下來 ─────────

    [Fact]
    public void ThrowingAPetIntoAnotherKnocksItFlying()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, TestUtil.Library.Get("bobo")!, 300, 1, pets);
        var b = Add(world, TestUtil.Library.Get("sprout")!, 640, 2, pets);
        b.Brain.Run(b, new Hold(30));
        double floor = b.Pos.Y;
        a.BeginDrag(new Vec2(480, floor - 60));
        for (int i = 0; i < 10; i++) { a.DragTo(new Vec2(480, floor - 60)); a.Update(Dt); }
        a.EndDrag(new Vec2(1400, -200));
        bool flew = false;
        Run(pets, 5, _ => flew |= !b.Grounded);
        Assert.True(flew, "沒有被撞飛");
        Assert.True(b.Pos.X > 660, $"應該往右飛：{b.Pos.X:0}");
        Assert.True(a.Grounded && b.Grounded);
        Assert.Equal(floor, b.Pos.Y, 1);
    }

    [Fact]
    public void DroppingAPetOnAnotherBouncesOffLikeATrampoline()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, TestUtil.Library.Get("bobo")!, 300, 1, pets);
        var b = Add(world, TestUtil.Library.Get("mochi")!, 640, 2, pets);
        b.Brain.Run(b, new Hold(30));
        double floor = b.Pos.Y;
        a.BeginDrag(new Vec2(642, floor - 260));
        for (int i = 0; i < 10; i++) { a.DragTo(new Vec2(642, floor - 260)); a.Update(Dt); }
        a.EndDrag(new Vec2(0, 0));
        bool bounced = false;
        double prevVy = 0;
        Run(pets, 4, _ =>
        {
            if (!a.Grounded && prevVy > 0 && a.Vel.Y < 0) bounced = true;
            prevVy = a.Vel.Y;
        });
        Assert.True(bounced, "沒有彈起來");
        Assert.True(b.Grounded, "下面那隻不該被撞飛");
        Assert.True(a.Grounded);
        Assert.True(a.OverlapWith(b, a.Pos.X) < 0.5, $"彈開後應該落在旁邊：{a.Pos.X:0} {b.Pos.X:0}");
    }

    [Fact]
    public void JumpingOntoAPetSquashesItAndThenMakesRoom()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, TestUtil.Library.Get("bobo")!, 560, 1, pets);
        var b = Add(world, TestUtil.Library.Get("sprout")!, 640, 2, pets);
        b.Brain.Run(b, new Hold(2));
        a.Brain.Run(a, new Jump(new Vec2(640, b.Pos.Y)));
        var names = new HashSet<string>();
        Run(pets, 1.5, _ => names.Add(b.Brain.CurrentName ?? ""));
        Assert.Contains("squashed", names);
        Run(pets, 8);
        Assert.True(a.OverlapWith(b, a.Pos.X) < 0.5 || !a.Grounded || !b.Grounded, $"沒有挪開：{a.Pos.X:0} {b.Pos.X:0}");
    }

    [Fact]
    public void ManyPetsTogetherStayHealthy()
    {
        // 所有寵物擠在一個小範圍裡、隨機丟來丟去：不會 NaN、不會跑出畫面、不會卡在空中
        var world = MakeWorld();
        var pets = new List<Pet>();
        int seed = 1;
        foreach (var def in TestUtil.Library.Playable)
            Add(world, def, 900 + seed * 10, seed++, pets);
        foreach (var p in pets) p.Area = new Range2(800, 1200);
        var rng = new Rng(3);
        Run(pets, 120, t =>
        {
            if (rng.Chance(0.01))
            {
                var p = pets[rng.Int(0, pets.Count)];
                if (p.Grounded || p.Def.Movement.Mode == MoveMode.Float)
                {
                    p.BeginDrag(new Vec2(rng.Range(700, 1100), rng.Range(300, 600)));
                    p.Update(Dt);
                    p.EndDrag(new Vec2(rng.Range(-1500, 1500), rng.Range(-800, 600)));
                }
            }
            foreach (var p in pets)
            {
                var b = world.Bounds;
                Assert.True(p.Pos.X >= b.Left - 1 && p.Pos.X <= b.Right + 1 && p.Pos.Y <= b.Bottom + 1, $"跑出畫面：{p}");
            }
        });
        Run(pets, 10);
        foreach (var p in pets)
            Assert.True(p.Grounded || p.Def.Movement.Mode == MoveMode.Float || p.Clinging, $"卡在空中：{p}");
    }

    [Fact]
    public void ThrowingPetsAtEachOtherNeverLosesOne()
    {
        // 很高、很矮的身體也一起丟：不會穿過地板、不會卡在空中
        var defs = TestUtil.Library.Playable.ToList();
        foreach (var h in new[] { 10, 34 })
            foreach (var id in new[] { "bobo", "mochi" })
            {
                var d = PetDraft.Open(TestUtil.Library, id);
                d.SetNumber("body.height", h);
                defs.Add(d.Definition!);
            }
        for (int seed = 1; seed <= 12; seed++)
        {
            var world = TestDesktop.MakeWorld(1280, 720, 8, seed, 2, windows: seed % 3);
            var mover = new TestDesktop.WindowMover(world, seed);
            var rng = new Rng(seed * 31);
            var pets = new List<Pet>();
            for (int i = 0; i < 6; i++)
            {
                var p = new Pet(defs[rng.Int(0, defs.Count)], world, 2, seed * 100 + i);
                p.PlaceOnFloor(500 + i * 30);
                pets.Add(p);
            }
            world.SetPets(pets);
            for (double t = 0; t < 150; t += Dt)
            {
                if (rng.Chance(0.02))
                {
                    var p = pets[rng.Int(0, pets.Count)];
                    var o = pets[rng.Int(0, pets.Count)];
                    if (p != o && !p.Dragged)
                    {
                        // 輪流：拿到對方頭上放手、從旁邊丟過去（滑鼠一定在螢幕裡）
                        bool drop = rng.Chance(0.5);
                        var at = drop ? new Vec2(o.Pos.X + rng.Range(-10, 10), o.Pos.Y - rng.Range(60, 400))
                                      : new Vec2(o.Pos.X - 150, o.Pos.Y - rng.Range(20, 120));
                        p.BeginDrag(new Vec2(Math.Clamp(at.X, 0, 1279), Math.Clamp(at.Y, 0, 719)));
                        p.Update(Dt);
                        p.EndDrag(drop ? new Vec2(rng.Range(-200, 200), rng.Range(-100, 300)) : new Vec2(rng.Range(600, 1600), rng.Range(-600, 300)));
                    }
                }
                if (rng.Chance(0.002)) foreach (var p in pets) p.Area = p.Area == null ? new Range2(300, 900) : null;
                mover.Update(Dt);
                foreach (var p in pets)
                {
                    p.Update(Dt);
                    Assert.True(MathX.IsFinite(p.Pos.X) && MathX.IsFinite(p.Pos.Y), $"NaN：{p}");
                    double floor = world.NearestFloor(p.Pos.X).Top;
                    Assert.True(p.Pos.Y <= floor + 1 && p.Pos.X >= -1 && p.Pos.X <= 1281, $"seed {seed} t={t:0.0}：跑出畫面 {p}");
                }
            }
            Run(pets, 10);
            foreach (var p in pets)
                Assert.True(p.Grounded || p.Clinging || p.Scripted || p.Def.Movement.Mode == MoveMode.Float, $"seed {seed}：卡在空中 {p}");
        }
    }

    [Fact]
    public void DraggingOntoTheTaskbarStopsAtTheFloor()
    {
        var world = MakeWorld();
        var pets = new List<Pet>();
        var a = Add(world, TestUtil.Library.Get("bobo")!, 400, 1, pets);
        double floor = a.Pos.Y;
        a.BeginDrag(new Vec2(500, 715)); // 滑鼠在工作列上
        for (int i = 0; i < 20; i++) { a.DragTo(new Vec2(500, 715)); a.Update(Dt); }
        Assert.True(a.Pos.Y <= floor + 0.5, $"{a.Pos.Y:0.0} > {floor}");
        a.EndDrag(new Vec2(0, 200));
        Run(pets, 2);
        Assert.True(a.Grounded);
        Assert.Equal(floor, a.Pos.Y, 1);
    }
}

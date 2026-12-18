using DesktopPet.Core.Definitions;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Simulation;

/// <summary>工作中：低頭專心做事（<c>work</c>），做一陣子偶爾抬頭看看四周。</summary>
public sealed class WorkBehavior : Behavior
{
    public override string Name => "work";
    public override bool CanStart(Pet pet) => pet.Work == JobState.Working;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var clip = pet.Def.Clip("work") != null ? "work" : "idle";
        yield return new PlayStep(clip, pet.Rng.Range(6, 14), until: p => p.Work != JobState.Working);
        if (pet.Work == JobState.Working && pet.Def.Clip("idle_look") != null && pet.Rng.Chance(0.35))
            yield return new PlayStep("idle_look");
    }
}

/// <summary>
/// 需要你：一開始（<see cref="UrgentFor"/> 秒內）走近滑鼠一點、一直跳起來揮手；
/// 之後安靜下來，只偶爾揮一下（每次只跑一輪，讓回家、回活動範圍這些事有機會先做）。
/// </summary>
public sealed class CallBehavior : Behavior
{
    public const double UrgentFor = 90;
    /// <summary>最多往滑鼠走多遠（不會整個跑過去）。</summary>
    public const double MaxApproach = 360;

    public override string Name => "call";
    public override bool Important => true;

    public static bool ShouldStart(Pet pet) => pet.Calling;

    public override IEnumerable<Step> Run(Pet pet)
    {
        var clip = pet.Def.Clip("call") != null ? "call" : pet.Def.Clip("surprised") != null ? "surprised" : "idle";
        if (pet.WorkStateTime < UrgentFor)
        {
            if (Approach(pet) is { } go) yield return go;
            if (!pet.Calling) yield break;
            pet.FaceCursorIfNear();
            yield return new PlayStep(clip, Math.Max(2, UrgentFor - pet.WorkStateTime), until: p => !p.Calling);
            yield break;
        }
        yield return new PlayStep("idle", pet.Rng.Range(6, 10), until: p => !p.Calling);
        if (!pet.Calling) yield break;
        pet.FaceCursorIfNear();
        var c = pet.Def.Clip(clip);
        yield return new PlayStep(clip, c is { Loop: true } ? c.Length * 2 : null, until: p => !p.Calling);
    }

    /// <summary>往滑鼠的方向走（飄）一段，停在離滑鼠一點距離的地方；太近、不同螢幕、住在資料夾裡、在工作視窗上就不動。</summary>
    public static Step? Approach(Pet pet)
    {
        var w = pet.World;
        if (!w.CursorKnown || pet.Station != null) return null;
        var cur = w.Cursor;
        if (w.ScreenAt(cur.X, cur.Y) is not { } cs || w.ScreenAt(pet.Pos.X, pet.Pos.Y - 1) is not { } ps || cs != ps) return null;
        double dx = cur.X - pet.Pos.X;
        double stop = 80 * pet.Scale;
        if (Math.Abs(dx) < stop + 60 * pet.Scale) return null;
        double x = pet.Pos.X + Math.Sign(dx) * Math.Min(Math.Abs(dx) - stop, MaxApproach * pet.Scale);

        if (pet.Def.Movement.Mode == MoveMode.Float)
        {
            var to = pet.SafeFloatTarget(new Vec2(x, pet.Pos.Y));
            return (to - pet.Pos).Length < 10 * pet.Scale ? null : new FloatTo(to, 1.5);
        }
        if (pet.Ground is not { } g) return null;
        double margin = pet.HalfWidth * 0.5;
        x = MathX.ClampOrMiddle(x, g.Left + margin, g.Right - margin);
        x = pet.UncrowdedWalkTarget(pet.SafeWalkTarget(x));
        return Math.Abs(x - pet.Pos.X) < 10 * pet.Scale ? null : new WalkTo(x, 1.5);
    }
}

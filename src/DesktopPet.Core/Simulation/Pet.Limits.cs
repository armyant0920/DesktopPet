using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Simulation;

/// <summary>
/// 寵物的「規矩」：打字時讓路（<see cref="World.KeepClear"/>）與活動範圍（<see cref="Area"/>）。
/// 走路、漂浮時不會從外面走進打字的地方，也不會走出活動範圍（物理層直接擋住）；
/// 行為挑目標時也會先避開，所以平常看起來只是「剛好不往那邊去」。
/// </summary>
public sealed partial class Pet
{
    /// <summary>
    /// 活動範圍：腳底的 x（螢幕座標）要在這之間；null = 不限。
    /// 住在資料夾裡、家也開著的時候以家為主（範圍暫時不算）。
    /// </summary>
    public Range2? Area { get; set; }

    /// <summary>擋到使用者打字的地方（由 App 變淡、讓滑鼠穿透；能動的話會自己走開）。</summary>
    public bool InTheWay { get; private set; }

    /// <summary>透明度倍率：平常 1，擋到打字時漸漸變成 <see cref="World.KeepClearOpacity"/>。</summary>
    public double Fade { get; private set; } = 1;

    /// <summary>正在讓路。</summary>
    public bool MakingWay => Brain.Current is MakeWayBehavior;

    /// <summary>模擬時間（秒）。</summary>
    public double Time => _time;

    /// <summary>下次可以「回到活動範圍」的時間（回不去時不會每一格都重試）。</summary>
    internal double NextAreaReturn;
    private double _nextMakeWay;

    /// <summary>
    /// 目前有效的活動範圍：夾在螢幕裡、至少有兩個身體寬；住在資料夾裡且家開著 = null。
    /// </summary>
    public Range2? ActiveArea
    {
        get
        {
            if (Area is not { } a || !MathX.IsFinite(a.Min) || !MathX.IsFinite(a.Max)) return null;
            if (Station != null) return null; // 住在資料夾裡、在工作視窗上工作：待在那個視窗上
            var b = World.Bounds;
            double left = b.Left + HalfWidth, right = b.Right - HalfWidth;
            if (right <= left) return null;
            double lo = Math.Max(Math.Min(a.Min, a.Max), left), hi = Math.Min(Math.Max(a.Min, a.Max), right);
            double minWidth = Math.Min(HalfWidth * 4, right - left);
            if (hi - lo < minWidth)
            {
                double c = Math.Clamp((Math.Min(a.Min, a.Max) + Math.Max(a.Min, a.Max)) * 0.5, left + minWidth * 0.5, right - minWidth * 0.5);
                lo = c - minWidth * 0.5;
                hi = c + minWidth * 0.5;
            }
            return new Range2(lo, hi);
        }
    }

    public bool InArea(double x) => ActiveArea is not { } a || (x >= a.Min && x <= a.Max);
    public double ClampToArea(double x) => ActiveArea is { } a ? Math.Clamp(x, a.Min, a.Max) : x;

    /// <summary>腳底在 (x, y) 時身體的範圍（不含跳動的高度）。</summary>
    public RectD BodyAt(double x, double y) => new(x - HalfWidth, y - BodyHeight, x + HalfWidth, y);

    /// <summary>腳底在 (x, y) 時會不會擋到打字的地方。</summary>
    public bool WouldBeInTheWay(double x, double y) => World.KeepClear is { } z && BodyAt(x, y).Intersects(z);

    /// <summary>
    /// 在目前的平台上走路的目標：夾在活動範圍裡，而且不走進打字的地方（走到它前面就停）。
    /// </summary>
    public double SafeWalkTarget(double target)
    {
        target = ClampToArea(target);
        if (World.KeepClear is { } z && Pos.Y > z.Top && Pos.Y - BodyHeight < z.Bottom)
        {
            double pad = 4 * Scale;
            double stopLeft = z.Left - HalfWidth, stopRight = z.Right + HalfWidth;
            if (Pos.X <= stopLeft) target = Math.Min(target, Math.Max(Pos.X, stopLeft - pad));
            else if (Pos.X >= stopRight) target = Math.Max(target, Math.Min(Pos.X, stopRight + pad));
        }
        return target;
    }

    /// <summary>漂浮型的目標：夾在活動範圍裡；落在打字的地方就換成旁邊最近的位置。</summary>
    public Vec2 SafeFloatTarget(Vec2 to)
    {
        to = to with { X = ClampToArea(to.X) };
        if (World.KeepClear is { } z && BodyAt(to.X, to.Y).Intersects(z))
            return EscapePoint(z, to) ?? Pos;
        return to;
    }

    /// <summary>
    /// 漂浮型：從 from 離開範圍 z 最近的位置（往左、往右、往上、往下），優先選活動範圍裡的；都不行 = null。
    /// </summary>
    public Vec2? EscapePoint(RectD z, Vec2 from)
    {
        var b = World.Bounds;
        double pad = 8 * Scale;
        var options = new Vec2[]
        {
            new(z.Left - HalfWidth - pad, from.Y),
            new(z.Right + HalfWidth + pad, from.Y),
            new(from.X, z.Top - pad),
            new(from.X, z.Bottom + BodyHeight + pad),
        };
        Vec2? best = null;
        double bestCost = double.MaxValue;
        foreach (var o in options)
        {
            if (o.X - HalfWidth < b.Left || o.X + HalfWidth > b.Right) continue;
            // 和 FloatPhysics 的上下限一樣
            if (o.Y < b.Top + BodyHeight * 1.3 || o.Y > World.NearestFloor(o.X).Top - 2 * Scale) continue;
            if (BodyAt(o.X, o.Y).Intersects(z)) continue;
            double cost = (o - from).Length + (InArea(o.X) ? 0 : 4000);
            if (cost < bestCost) { bestCost = cost; best = o; }
        }
        return best;
    }

    /// <summary>每一格：有沒有擋到打字、透明度、需要的話開始讓路。</summary>
    private void UpdateKeepClear(double dt)
    {
        InTheWay = !Dragged && World.KeepClear is { } z && BodyAt(Pos.X, Pos.Y).Intersects(z);
        double target = InTheWay ? Math.Clamp(World.KeepClearOpacity, 0.05, 1) : 1;
        // 變淡要快（不要擋住剛打的字），恢復慢一點
        Fade = MathX.Approach(Fade, target, dt * (InTheWay ? 5 : 1.2));
        if (InTheWay && !MakingWay && _time >= _nextMakeWay && !Dragged && !Airborne && !Clinging && !Scripted && !_landing && !_airInterrupt
            && (Grounded || Def.Movement.Mode == MoveMode.Float))
        {
            _nextMakeWay = _time + 1.5;
            Brain.Run(this, new MakeWayBehavior());
        }
    }

    /// <summary>
    /// 這一步會不會從外面走進打字的地方、或走出活動範圍（已經在裡面／外面的可以出來／回去）。
    /// </summary>
    private bool CrossesLimit(double nx, double ny)
    {
        if (World.KeepClear is { } z && !MakingWay && BodyAt(nx, ny).Intersects(z) && !BodyAt(Pos.X, Pos.Y).Intersects(z))
            return true;
        if (Brain.Current?.KeepsToArea != false && ActiveArea is { } a
            && Pos.X >= a.Min && Pos.X <= a.Max && (nx < a.Min || nx > a.Max))
            return true;
        return false;
    }
}

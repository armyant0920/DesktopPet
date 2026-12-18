using DesktopPet.Core.Animation;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Rendering;

namespace DesktopPet.Core.Simulation;

public enum MotorKind { None, Walk, FloatTo, Climb }

public readonly record struct Motor(MotorKind Kind, double TargetX, Vec2 Target, double SpeedMul, bool AllowDrop)
{
    public static readonly Motor None = new(MotorKind.None, 0, default, 0, false);
}

/// <summary>
/// 一隻活在桌面上的寵物：物理、動畫、行為、互動都在這裡整合。
/// 這個類別不依賴任何 UI，平台層只需要：每幀呼叫 Update()、Render()，並轉送滑鼠事件。
/// 座標：世界座標為螢幕實體像素；Pos 是「腳底中心」。
/// </summary>
public sealed partial class Pet
{
    private static int _nextId;

    public int Id { get; } = Interlocked.Increment(ref _nextId);
    public PetDefinition Def { get; private set; }
    public World World { get; private set; }
    public Rng Rng { get; }
    public SlimeRig Rig { get; private set; }
    public EffectSystem Fx { get; }
    public AnimationPlayer Anim { get; } = new();
    public Brain Brain { get; private set; }
    public Pose Pose { get; } = new();

    public Vec2 Pos;
    public Vec2 Vel;
    public bool Grounded { get; private set; }
    public Platform? Ground { get; private set; }
    public int Facing = 1;
    public Motor Motor = Motor.None;
    public MoveResult LastMove = MoveResult.None;
    public RectD? BlockedBy { get; private set; }
    public bool JumpOwnedByBehavior;

    /// <summary>世界像素 / 美術像素。</summary>
    public double Scale { get; set; }

    public bool Dragged { get; private set; }
    public bool Asleep { get; set; }
    /// <summary>預覽模式：不跑大腦與物理，只播放指定動畫（給 petkit 與編輯器用）。</summary>
    public bool PreviewMode { get; private set; }
    public bool BeingPetted { get; private set; }
    public double AwakeTime { get; private set; }
    /// <summary>有東西（例如拖曳中的檔案）停在身上：寵物停下來看著它。由外部設定與清除。</summary>
    public bool Attention { get; private set; }
    /// <summary>被選到（滑鼠停在身上、開著牠的選單或小卡）：停下手邊的事原地等。由 App 用 <see cref="SetHeld"/> 每一格設定。</summary>
    public bool Held { get; private set; }
    private bool _holdPending;

    /// <summary>住在哪個資料夾（<see cref="WindowSurface.FolderKey"/>）；null = 自由的桌面寵物。</summary>
    public string? HomeKey { get; set; }
    public bool IsResident => HomeKey != null;
    /// <summary>家（顯示著那個資料夾或它的子資料夾、看得到的視窗）；沒開著就是 null。</summary>
    public WindowSurface? HomeWindow => HomeKey != null && World.FindFolderWindow(HomeKey) is { Visible: true } w ? w : null;

    /// <summary>手上的工作所在的視窗（終端機、VS Code、瀏覽器…的 Handle；0 = 沒有）。由 App 用 <see cref="SetWorkWindow"/> 設定。</summary>
    public long WorkWindow { get; private set; }
    /// <summary>工作所在的視窗（看得到的時候）。</summary>
    public WindowSurface? WorkPlace => WorkWindow != 0 && World.FindWindow(WorkWindow) is { Visible: true } w ? w : null;
    /// <summary>
    /// 應該待在哪個視窗上：住在資料夾裡 = 家；不然是手上工作的視窗；null = 整個桌面都可以去。
    /// 有的話不會自己跳下來、不爬別的視窗、不管活動範圍，離開了會回去（<see cref="HomeBehavior"/>）。
    /// </summary>
    public WindowSurface? Station => IsResident ? HomeWindow : WorkPlace;
    /// <summary>工作剛結束時站著的那個工作視窗：站在上面的話跳下來回到桌面。</summary>
    private long _leaveWindow;

    /// <summary>正抓著的牆（爬在視窗側邊）；null = 沒有。</summary>
    public Wall? Wall { get; private set; }
    public bool Clinging => Wall != null;
    /// <summary>抓著（或正要爬上）哪個視窗的哪一側。</summary>
    public WindowSurface? ClingWindow { get; private set; }
    public int ClingSide { get; private set; }
    /// <summary>位置由行為的步驟直接控制（例如翻上視窗頂邊）：這段時間不跑物理。</summary>
    public bool Scripted { get; set; }
    /// <summary>爬牆速度（世界像素/秒，不含動畫的 drive）。</summary>
    public double ClimbSpeed => (Def.Movement.ClimbSpeed > 0 ? Def.Movement.ClimbSpeed : Math.Max(14, Def.Movement.Speed * 0.7)) * Scale;

    private bool _forcedSleep;
    private bool _airInterrupt;
    private double _landingTime;
    private bool _thrown;
    private bool _landing;
    private bool _ouch;
    private Vec2 _dragTarget;
    private Vec2 _dragVel;
    private double _prevVelX;
    private double _petAccum;
    private double _petHold;
    private Vec2 _lastCursor;
    private readonly List<double> _clicks = new();
    private double _time;
    private readonly double[] _ambientTimers;

    public Pet(PetDefinition def, World world, double scale, int seed)
    {
        Def = def;
        World = world;
        Scale = scale;
        Rng = new Rng(seed);
        Rig = new SlimeRig(def, seed * 31 + 7);
        Fx = new EffectSystem(seed * 17 + 3);
        Brain = new Brain(def);
        Anim.Resolver = n => Def.Clip(n);
        _ambientTimers = new double[32];
        ResetAmbient();
        AwakeTime = 30;
        _bumpConfig = BumpConfigOf(def);
    }

    // ───────── 尺寸 ─────────

    public double HalfWidth => Def.Body.Width * 0.5 * Scale;
    public double BodyHeight => Def.Body.Height * Scale;
    public Vec2 WorldArt => new(Pos.X / Scale, Pos.Y / Scale);

    /// <summary>寵物畫布在螢幕上的左上角。</summary>
    public (int X, int Y) CanvasOrigin
        => ((int)Math.Round(Pos.X - Def.Canvas.OriginX * Scale), (int)Math.Round(Pos.Y - (Def.Canvas.OriginY + 1) * Scale));

    /// <summary>身體大致範圍（用於摸摸偵測）。</summary>
    public RectD BodyRect => new(Pos.X - HalfWidth, Pos.Y - BodyHeight - Pose.Hop * Scale, Pos.X + HalfWidth, Pos.Y - Pose.Hop * Scale);

    public bool IsLanding => _landing;
    /// <summary>不在地上（跳、掉、爬牆中）：這時不理會點擊與摸摸。</summary>
    public bool IsBusyInAir => !Grounded && Def.Movement.Mode != MoveMode.Float;
    /// <summary>真的在空中（跳躍或掉落），不是抓著牆或由步驟控制。</summary>
    public bool Airborne => IsBusyInAir && !Clinging && !Scripted;

    public bool ForcedSleep
    {
        get => _forcedSleep;
        set
        {
            if (_forcedSleep == value) return;
            _forcedSleep = value;
            if (value && !Dragged && !IsBusyInAir) Brain.Run(this, new SleepBehavior { Forced = true, Config = new BehaviorConfig { Name = "sleep" } });
        }
    }

    // ───────── 生命週期 ─────────

    /// <summary>熱重載：換成新的定義但保留位置。</summary>
    public void Reload(PetDefinition def)
    {
        Def = def;
        Rig = new SlimeRig(def, Rng.Int(0, int.MaxValue));
        Brain.Interrupt(this);
        Brain = new Brain(def);
        _bumpConfig = BumpConfigOf(def);
        _pendingBump = null;
        Fx.Clear();
        _landing = false;
        if (Def.Clip("idle") is { } idle) Anim.Play(idle, true);
        ResetAmbient();
        if (_forcedSleep) { _forcedSleep = false; ForcedSleep = true; }
    }

    public void SetWorld(World world) => World = world;

    /// <summary>進入預覽模式並播放某段動畫（移動類動畫會帶著慣性前進，但畫面上保持置中）。</summary>
    public void PreviewClip(Clip clip, double speedMul = 1)
    {
        PreviewMode = true;
        Grounded = true;
        Anim.Play(clip, true);
        bool moving = clip.Tracks.ContainsKey("drive") || clip.Name is "walk" or "dash";
        Motor = moving ? new Motor(MotorKind.Walk, double.MaxValue, default, speedMul, true) : Motor.None;
        if (clip.Name is "sleep" or "sleep_start") Asleep = true;
    }

    /// <summary>把寵物放在某個 x 的地板上。</summary>
    public void PlaceOnFloor(double x)
    {
        ClearCling();
        var floor = World.NearestFloor(x);
        x = MathX.ClampOrMiddle(x, floor.Left + HalfWidth, floor.Right - HalfWidth);
        Pos = new Vec2(x, floor.Top);
        if (Def.Movement.Mode == MoveMode.Float)
        {
            Pos = new Vec2(x, floor.Top - Def.Movement.FloatHeight.Min * Scale);
            Grounded = false;
        }
        else
        {
            Grounded = true;
            Ground = floor;
        }
        Vel = Vec2.Zero;
    }

    /// <summary>瞬間移動。</summary>
    public void Warp(Vec2 p)
    {
        ClearCling();
        Pos = p;
        Vel = Vec2.Zero;
        if (Def.Movement.Mode == MoveMode.Float) { Grounded = false; Ground = null; return; }
        var s = World.FindSupport(p.X, p.Y, 3);
        if (s != null) { Grounded = true; Ground = s; Pos = new Vec2(p.X, s.Top); }
        else { Grounded = false; Ground = null; }
    }

    /// <summary>由行為發起的跳躍。</summary>
    public void Launch(Vec2 velocity)
    {
        Vel = velocity;
        Grounded = false;
        Ground = null;
        JumpOwnedByBehavior = true;
        _thrown = false;
        Pos = new Vec2(Pos.X, Pos.Y - 0.5);
    }

    // ───────── 視窗：站、爬、掛 ─────────

    /// <summary>貼在牆上時身體中心的 x（稍微壓到視窗邊框，看起來是抓著）。</summary>
    public double ClingX(Wall wall) => wall.X + wall.Side * HalfWidth * 0.78;

    /// <summary>抓住牆，腳底在 feetY。</summary>
    public void ClingTo(Wall wall, double feetY)
    {
        Wall = wall;
        ClingWindow = wall.Window;
        ClingSide = wall.Side;
        Scripted = false;
        Grounded = false;
        Ground = null;
        Vel = Vec2.Zero;
        Facing = -wall.Side;
        _thrown = false;
        _landing = false;
        _airInterrupt = false;
        JumpOwnedByBehavior = false;
        Pos = new Vec2(ClingX(wall), ClampOnWall(wall, feetY));
        Rig.AddJiggle(-0.15);
    }

    /// <summary>抓著牆時腳底可以到的範圍：最高到頭探出頂邊，最低到牆底。</summary>
    public double ClampOnWall(Wall wall, double feetY)
        => MathX.ClampOrMiddle(feetY, wall.Top + BodyHeight * 0.4, Math.Max(wall.Top + BodyHeight * 0.4, wall.Bottom));

    /// <summary>
    /// 放手（或被迫鬆手）。panic = 驚慌地掉下去（播 fall）。
    /// 可以在步驟裡呼叫：不會打斷大腦，落地後才換下一件事。
    /// </summary>
    public void LetGo(bool panic)
    {
        int side = ClingSide;
        ClearCling();
        Grounded = false;
        Ground = null;
        Vel = new Vec2(side * 25 * Scale, panic ? -40 * Scale : 0);
        _airInterrupt = true;
        _thrown = panic;
        JumpOwnedByBehavior = false;
        if (panic && Def.Clip("fall") is { } f) Anim.Play(f, true);
    }

    /// <summary>從平台邊緣滑下去（驚慌地掉下去）。可以在步驟裡呼叫。</summary>
    public void TumbleOff(int dir)
    {
        ClearCling();
        Grounded = false;
        Ground = null;
        Vel = new Vec2(dir * 45 * Scale, -60 * Scale);
        _airInterrupt = true;
        _thrown = true;
        JumpOwnedByBehavior = false;
        if (Def.Clip("fall") is { } f) Anim.Play(f, true);
    }

    /// <summary>直接站到某個平台上（翻上視窗、從牆上下來）。</summary>
    public void StandOn(Platform p, double x)
    {
        ClearCling();
        Grounded = true;
        Ground = p;
        Vel = Vec2.Zero;
        Pos = new Vec2(MathX.ClampOrMiddle(x, p.Left, p.Right), p.Top);
    }

    /// <summary>步驟開始控制位置（例如翻身、跳上牆）。記住是哪個視窗，視窗移動時跟著動。</summary>
    public void BeginScript(WindowSurface? window, int side)
    {
        Scripted = true;
        ClingWindow = window;
        ClingSide = side;
        Wall = null;
        Grounded = false;
        Ground = null;
        Vel = Vec2.Zero;
    }

    /// <summary>步驟沒有正常結束（被打斷）時呼叫：還在半空中就自然掉下去。</summary>
    public void AbortScript()
    {
        if (!Scripted) return;
        Scripted = false;
        ClingWindow = null;
        if (!Grounded && !Clinging)
        {
            Vel = Vec2.Zero;
            _airInterrupt = true;
            if (Def.Clip("jump_fall") is { } c) Anim.Play(c);
        }
    }

    private void ClearCling()
    {
        Wall = null;
        ClingWindow = null;
        Scripted = false;
        if (Motor.Kind == MotorKind.Climb) Motor = Motor.None;
    }

    /// <summary>是不是待在家（自己的資料夾視窗）上。沒有家、或家沒開著時視為 true。</summary>
    public bool AtHome() => IsOn(HomeWindow);

    /// <summary>是不是待在該待的視窗（<see cref="Station"/>）上；沒有的話視為 true。</summary>
    public bool AtStation() => IsOn(Station);

    /// <summary>
    /// 工作所在的視窗換了（0 = 沒有工作、或工作不在任何視窗裡）。
    /// 剛有工作：不在那個視窗上就馬上過去；工作結束：站在那個視窗上的話之後跳下來回到桌面。
    /// </summary>
    public void SetWorkWindow(long handle)
    {
        if (handle == WorkWindow) return;
        long old = WorkWindow;
        WorkWindow = handle;
        if (handle == 0) { _leaveWindow = old; return; }
        _leaveWindow = 0;
        if (PreviewMode || IsResident || Dragged || IsBusyInAir || ForcedSleep || InTheWay || Clinging || Scripted) return;
        if (Brain.Current is { Important: true }) return;
        if (HomeBehavior.ShouldStart(this)) Brain.Run(this, HomeBehavior.For(this));
    }

    /// <summary>工作結束了、還站在那個工作視窗上：跳下來（每次只問一次）。</summary>
    internal bool ShouldLeaveWorkWindow()
    {
        if (_leaveWindow == 0) return false;
        if (Station != null) { _leaveWindow = 0; return false; }
        if (!Grounded) return false; // 還在爬、在空中：之後再看
        bool on = Ground?.Window?.Handle == _leaveWindow;
        _leaveWindow = 0;
        return on && Def.Movement.Mode != MoveMode.Float;
    }

    private bool IsOn(WindowSurface? home)
    {
        if (home == null) return true;
        if (Clinging || Scripted) return ClingWindow == home;
        if (Grounded && Ground?.Window == home) return true;
        var f = home.Frame;
        bool insideX = Pos.X >= f.Left && Pos.X <= f.Right;
        if (Def.Movement.Mode == MoveMode.Float)
            return insideX && Pos.Y <= f.Bottom && Pos.Y >= f.Top - Def.Movement.FloatHeight.Max * Scale - BodyHeight;
        // 例如最大化的視窗：站在它下緣的工作列上也算在家
        return Grounded && insideX && Pos.Y >= f.Top && Pos.Y <= f.Bottom + 4;
    }

    private WindowSurface? _rideWin;
    private int _rideMode;
    private double _rideL, _rideT, _rideR, _rideB;

    /// <summary>站在（或抓著）的視窗移動了：跟著一起移動。</summary>
    private void FollowWindow()
    {
        WindowSurface? win = null;
        int mode = 0;
        if (Clinging || Scripted) { win = ClingWindow; mode = ClingSide; }
        else if (Grounded) win = Ground?.Window;
        if (win != _rideWin || mode != _rideMode)
        {
            _rideWin = win;
            _rideMode = mode;
            if (win != null) (_rideL, _rideT, _rideR, _rideB) = (win.ShiftLeft, win.ShiftTop, win.ShiftRight, win.ShiftBottom);
            return;
        }
        if (win == null) return;
        double dL = win.ShiftLeft - _rideL, dT = win.ShiftTop - _rideT, dR = win.ShiftRight - _rideR, dB = win.ShiftBottom - _rideB;
        (_rideL, _rideT, _rideR, _rideB) = (win.ShiftLeft, win.ShiftTop, win.ShiftRight, win.ShiftBottom);
        if (dL == 0 && dT == 0 && dR == 0 && dB == 0) return;
        // 整個視窗移動：跟著移動；只是拉邊框改大小：只跟著自己貼著的那條邊
        bool movedX = Math.Abs(dL - dR) < 0.5, movedY = Math.Abs(dT - dB) < 0.5;
        double dx = mode == 0 ? (movedX ? dL : 0) : mode < 0 ? dL : dR;
        double dy = mode == 0 ? dT : (movedY ? dT : 0);
        Pos = new Vec2(Pos.X + dx, Pos.Y + dy);
    }

    /// <summary>抓在牆上：沒有重力，由 Climb 馬達上下移動。牆不見了（視窗被移走、關掉、擋住）就掉下去。</summary>
    private void ClingPhysics(double dt)
    {
        double mid = Pos.Y - BodyHeight * 0.5;
        var wall = World.FindWall(ClingWindow, ClingSide, mid);
        if (wall == null || mid < wall.Top - BodyHeight || mid > wall.Bottom + BodyHeight * 0.5)
        {
            LetGo(panic: true);
            Brain.Interrupt(this);
            return;
        }
        Wall = wall;
        double y = Pos.Y;
        if (Motor.Kind == MotorKind.Climb)
        {
            double speed = ClimbSpeed * Motor.SpeedMul * Math.Max(0, Anim.Num("drive", 1));
            y = MathX.Approach(y, Motor.Target.Y, speed * dt);
        }
        Pos = new Vec2(ClingX(wall), ClampOnWall(wall, y));
        Facing = -wall.Side;
    }

    // ───────── 互動 ─────────

    public void BeginDrag(Vec2 cursor)
    {
        if (Dragged) return;
        Dragged = true;
        LeftForHome = false;
        Brain.Interrupt(this);
        ClearCling();
        Asleep = false;
        _landing = false;
        _airInterrupt = false;
        JumpOwnedByBehavior = false;
        Grounded = false;
        Ground = null;
        Vel = Vec2.Zero;
        _dragVel = Vec2.Zero;
        _dragTarget = DragAnchor(cursor);
        if (Def.Clip("drag") is { } c) Anim.Play(c, true);
        Rig.AddJiggle(-0.25);
    }

    private Vec2 DragAnchor(Vec2 cursor)
    {
        var a = new Vec2(cursor.X, cursor.Y + Def.Body.Height * 1.05 * Scale);
        // 拖到工作列上：腳停在地板上（放手時才不會從地板下面掉下去）
        if (World.ScreenAt(cursor.X, cursor.Y) is { } s && a.Y > s.WorkArea.Bottom) a = a with { Y = s.WorkArea.Bottom };
        return a;
    }

    public void DragTo(Vec2 cursor)
    {
        if (Dragged) _dragTarget = DragAnchor(cursor);
    }

    public void EndDrag(Vec2 throwVelocity)
    {
        if (!Dragged) return;
        Dragged = false;
        double max = 1600 * Scale / 3;
        double sp = throwVelocity.Length;
        Vel = sp > max ? throwVelocity * (max / sp) : throwVelocity;
        _thrown = true;
        AwakeTime = 0;
        if (Def.Movement.Mode == MoveMode.Float)
        {
            _thrown = false;
            if (Def.Clip("happy") is { }) Brain.Run(this, new ReactBehavior("drop", "surprised"));
            return;
        }
        Grounded = false;
        _airInterrupt = true;
        if (Def.Clip("fall") is { } f) Anim.Play(f, true);
    }

    public void Click()
    {
        if (Dragged || IsBusyInAir) return;
        _clicks.Add(_time);
        _clicks.RemoveAll(t => _time - t > 1.6);
        if (ForcedSleep) { Rig.AddJiggle(0.2); return; }
        if (Asleep)
        {
            Asleep = false;
            AwakeTime = 0;
            Brain.Run(this, new ReactBehavior("woken", "wake", "surprised"));
        }
        else if (_clicks.Count >= 4)
        {
            _clicks.Clear();
            Brain.Run(this, new ReactBehavior("dizzy", "dizzy"));
        }
        else Brain.Run(this, new ReactBehavior("clicked", "happy"));
    }

    public void DoubleClick() => Click();

    /// <summary>回家的動畫播完了（<see cref="LeaveForHome"/>）：App 可以把視窗藏起來。</summary>
    public bool LeftForHome { get; internal set; }

    /// <summary>正在回家（播放回家的動畫）。</summary>
    public bool LeavingForHome => Brain.Current is LeaveForHomeBehavior;

    /// <summary>
    /// 住在資料夾裡、家沒開著：開心一下、「啵」一聲消失，播完時 <see cref="LeftForHome"/> = true。
    /// 已經在回家、被拖著時不做。
    /// </summary>
    public void LeaveForHome()
    {
        if (LeavingForHome || Dragged) return;
        LeftForHome = false;
        Brain.Interrupt(this);
        Brain.Run(this, new LeaveForHomeBehavior());
    }

    /// <summary>
    /// 住進某個資料夾（<see cref="WindowSurface.FolderKey"/>；null = 搬回桌面）。
    /// 家開著的話直接出現在頂邊離 <paramref name="nearX"/> 最近的位置（被拖著也會放開），回傳 true。
    /// </summary>
    public bool MoveInto(string? homeKey, double? nearX = null)
    {
        HomeKey = homeKey;
        if (homeKey == null)
        {
            if (Dragged) EndDrag(Vec2.Zero);
            return false;
        }
        return ArriveHome(nearX, "moved_in", "heart");
    }

    /// <summary>
    /// 家剛出現（打開了那個資料夾、從最小化還原）：直接出現在家裡，播放 teleport_in。
    /// 沒有家或家沒開著時回傳 false。
    /// </summary>
    public bool ArriveHome(double? nearX = null, string reaction = "arrive", string? fx = "sparkle")
    {
        var home = HomeWindow;
        if (home == null) return false;
        LeftForHome = false;
        var spot = nearX is { } x ? HomeBehavior.SpotNear(this, home, x) : HomeBehavior.Spot(this, home);
        if (spot == null) return false;
        Dragged = false;
        _landing = false;
        _airInterrupt = false;
        _thrown = false;
        _ouch = false;
        JumpOwnedByBehavior = false;
        Asleep = false;
        Brain.Interrupt(this);
        var p = spot.Value;
        if (Def.Movement.Mode == MoveMode.Float) p = new Vec2(p.X, p.Y - Def.Movement.FloatHeight.Min * Scale);
        Warp(p);
        Brain.Run(this, new ReactBehavior(reaction, "teleport_in", "happy"));
        if (fx != null) SpawnFx(fx);
        return true;
    }

    /// <summary>
    /// 對外部事件做反應（例如幫忙搜尋、收到檔案）：播放幾段動畫並可加一個特效。
    /// 被拖著、在空中跳、或專注模式時不打擾，回傳 false。睡著的話會先醒來。
    /// </summary>
    public bool React(string name, string? fx, params string[] clips)
    {
        if (Dragged || IsBusyInAir || ForcedSleep) return false;
        if (Asleep)
        {
            Asleep = false;
            AwakeTime = 0;
        }
        Brain.Run(this, new ReactBehavior(name, clips));
        if (fx != null) SpawnFx(fx);
        return true;
    }

    /// <summary>開始／結束「注意」：有檔案被拖到身上時停下來等，拿走或放下後恢復。</summary>
    public void SetAttention(bool on)
    {
        if (Attention == on) return;
        Attention = on;
        if (on && !Dragged && !IsBusyInAir && !ForcedSleep && Brain.CurrentName != "attention")
        {
            Asleep = false;
            Brain.Run(this, new AttentionBehavior());
            SpawnFx("exclaim");
        }
    }

    /// <summary>
    /// 被選到／放開（App 每一格呼叫）：被選到時停下手邊的事、原地等你（<see cref="HeldBehavior"/>），
    /// 你在看牠的對話框、選單、小卡時就不會走開。
    /// 在空中、被拖著、睡著、抓著牆、正在做重要的事（被摸、讓路、回家…）時先不打斷，做完再停下來。
    /// 停下來之後被點了（開心一下）也沒關係：反應做完又會回來等。
    /// </summary>
    public void SetHeld(bool on)
    {
        if (!on)
        {
            Held = false;
            _holdPending = false;
            return;
        }
        if (!Held)
        {
            Held = true;
            _holdPending = true;
        }
        if (!_holdPending) return;
        if (Brain.Current is HeldBehavior)
        {
            _holdPending = false;
            return;
        }
        // 睡著的不吵醒（醒來之後由大腦接著停下來等）
        if (Asleep || ForcedSleep || PreviewMode)
        {
            _holdPending = false;
            return;
        }
        if (Dragged || IsBusyInAir || Clinging || Brain.Current is { Important: true }) return;
        _holdPending = false;
        Brain.Run(this, new HeldBehavior());
    }

    // ───────── 每幀更新 ─────────

    public void Update(double dt)
    {
        if (dt <= 0) return;
        dt = Math.Min(dt, 0.1);
        _time += dt;
        if (!Asleep) AwakeTime += dt;

        if (PreviewMode)
        {
            if (Motor.Kind == MotorKind.Walk)
                Pos = Pos with { X = Pos.X + Facing * Def.Movement.Speed * Scale * Motor.SpeedMul * Anim.Num("drive", 1) * dt };
            Anim.Update(dt, OnClipEvent);
            BuildPose();
            Rig.Update(dt, Pose, WorldArt, Facing);
            Fx.Update(dt);
            UpdateAmbient(dt);
            return;
        }

        UpdatePetting(dt);
        UpdateKeepClear(dt);
        UpdateWork(dt);

        if (Dragged) UpdateDrag(dt);
        else
        {
            FollowWindow();
            // 安全網：在等「落地之後再換下一件事」，但其實已經不在空中了（被直接放到平台上、變成抓著牆…），
            // 不會有落地這件事：不要一直等下去（大腦不動 = 寵物停格）
            if (_airInterrupt && !Airborne && !_landing)
            {
                _airInterrupt = false;
                _ouch = false;
                Brain.Interrupt(this);
            }
            if (!_airInterrupt && (!Airborne || JumpOwnedByBehavior)) Brain.Update(this, dt);
            if (Scripted) { }
            else if (Clinging) ClingPhysics(dt);
            else if (Def.Movement.Mode == MoveMode.Float) FloatPhysics(dt);
            else GroundPhysics(dt);
            ApplyPendingBump();
            UpdateCrowding(dt);
        }

        // 空中動畫
        if (!Dragged && Airborne && !_landing)
        {
            string name = _thrown ? "fall" : Vel.Y < 0 ? "jump_up" : "jump_fall";
            if (Def.Clip(name) is { } c && Anim.Current != c && !(Anim.Current?.Name is "jump_prep" or "jump_charge" && !Anim.Finished))
                Anim.Play(c);
        }

        Anim.Update(dt, OnClipEvent);

        if (_landing) _landingTime += dt;
        // 落地動畫播完（或被換掉；動畫設成重複播放時最多等兩秒）
        if (_landing && (Anim.Finished || Anim.Current?.Name != "land" || _landingTime > 2))
        {
            _landing = false;
            _landingTime = 0;
            if (_airInterrupt)
            {
                _airInterrupt = false;
                Brain.Interrupt(this);
                if (_ouch) Brain.Run(this, new ReactBehavior("ouch", "dizzy"));
            }
            _ouch = false;
        }

        BuildPose();
        Rig.Update(dt, Pose, WorldArt, Facing);
        Fx.Update(dt);
        UpdateAmbient(dt);
    }

    private void UpdateDrag(double dt)
    {
        var prev = Pos;
        var target = _dragTarget;
        Pos = new Vec2(MathX.Lerp(Pos.X, target.X, Math.Min(1, dt * 30)), MathX.Lerp(Pos.Y, target.Y, Math.Min(1, dt * 30)));
        var v = (Pos - prev) / dt;
        var accel = (v - _dragVel) / dt;
        _dragVel = v;
        Rig.Sway.V += Math.Clamp(accel.X / Scale, -4000, 4000) * dt * 0.06;
        Rig.Jiggle.V += Math.Clamp(-accel.Y / Scale, -4000, 4000) * dt * 0.0012;
        if (Math.Abs(v.X) > 30) Facing = Math.Sign(v.X);
        if (Def.Clip("drag") is { } c && Anim.Current != c) Anim.Play(c);
    }

    private void GroundPhysics(double dt)
    {
        var m = Def.Movement;
        var b = World.Bounds;
        if (Grounded)
        {
            double vx = 0;
            if (Motor.Kind == MotorKind.Walk)
            {
                double speed = m.Speed * Scale * Motor.SpeedMul;
                if (m.Mode == MoveMode.Hop) vx = Facing * speed * Anim.Num("drive", 1);
                else { Vel = Vel with { X = MathX.Approach(Vel.X, Facing * speed, m.Accel * Scale * dt) }; vx = Vel.X; }
            }
            else if (m.Mode == MoveMode.Slide)
            {
                Vel = Vel with { X = MathX.Approach(Vel.X, 0, m.Accel * Scale * 1.5 * dt) };
                vx = Vel.X;
            }
            if (m.Mode == MoveMode.Slide)
            {
                double ax = (Vel.X - _prevVelX) / dt;
                _prevVelX = Vel.X;
                Rig.Sway.V += Math.Clamp(-ax / Scale, -3000, 3000) * dt * 0.05;
            }
            if (vx != 0) MoveHorizontal(vx * dt);

            var sup = World.FindSupport(Pos.X, Pos.Y, 3);
            if (sup == null)
            {
                Grounded = false;
                Ground = null;
                Vel = new Vec2(vx * 0.8, 0);
                if (!JumpOwnedByBehavior)
                {
                    _airInterrupt = true;
                    Brain.Interrupt(this);
                }
            }
            else
            {
                Ground = sup;
                Pos = Pos with { Y = sup.Top };
            }
            return;
        }

        // 空中
        Vel = Vel with { Y = Vel.Y + m.Gravity * Scale * dt };
        double nx = Pos.X + Vel.X * dt, ny = Pos.Y + Vel.Y * dt;
        if (nx - HalfWidth < b.Left) { nx = b.Left + HalfWidth; Vel = Vel with { X = Math.Abs(Vel.X) * m.Bounciness }; Rig.AddSway(-0.4); }
        if (nx + HalfWidth > b.Right) { nx = b.Right - HalfWidth; Vel = Vel with { X = -Math.Abs(Vel.X) * m.Bounciness }; Rig.AddSway(0.4); }
        if (ny - BodyHeight < b.Top) { ny = b.Top + BodyHeight; Vel = Vel with { Y = Math.Max(0, Vel.Y) }; }
        // 撞到別的寵物：速度已經改成彈開的方向，這一格就不再照原本的速度移動（不然可能穿過地板）
        if (_thrown && KnockNeighbors(nx, ny)) return;
        if (Vel.Y > 0 && World.FindLanding(nx, Pos.Y, ny) is { } land)
        {
            Pos = new Vec2(nx, land.Top);
            Land(land);
            return;
        }
        // 安全網：腳跑到工作列裡（不該在的地方）就放回那個螢幕的地板上
        if (World.ScreenAt(nx, ny) is { } screen && ny > screen.WorkArea.Bottom + 0.5
            && World.FindSupport(nx, screen.WorkArea.Bottom, 1) is { Kind: PlatformKind.Floor } floor)
        {
            Pos = new Vec2(nx, floor.Top);
            Land(floor);
            return;
        }
        Pos = new Vec2(nx, ny);
        if (!MathX.IsFinite(Pos.X) || !MathX.IsFinite(Pos.Y) || Pos.Y > b.Bottom + 400 * Scale) Rescue();
    }

    private void FloatPhysics(double dt)
    {
        var m = Def.Movement;
        var b = World.Bounds;
        Grounded = false;
        Ground = null;
        if (Motor.Kind == MotorKind.FloatTo)
        {
            var d = Motor.Target - Pos;
            double dist = d.Length;
            double speed = m.Speed * Scale * Motor.SpeedMul;
            var want = dist > 0.01 ? d * (Math.Min(speed, dist * 2.5) / dist) : Vec2.Zero;
            Vel = new Vec2(MathX.Approach(Vel.X, want.X, m.Accel * Scale * dt), MathX.Approach(Vel.Y, want.Y, m.Accel * Scale * dt));
        }
        else Vel = Vel * Math.Exp(-2.5 * dt);
        double ax = (Vel.X - _prevVelX) / dt;
        _prevVelX = Vel.X;
        Rig.Sway.V += Math.Clamp(-ax / Scale, -3000, 3000) * dt * 0.04;
        double nx = MathX.ClampOrMiddle(Pos.X + Vel.X * dt, b.Left + HalfWidth, b.Right - HalfWidth);
        var floor = World.NearestFloor(nx);
        double ny = MathX.ClampOrMiddle(Pos.Y + Vel.Y * dt, b.Top + BodyHeight * 1.3, floor.Top - 2 * Scale);
        if (CrossesLimit(nx, ny))
        {
            // 不飄進打字的地方、不飄出活動範圍
            nx = Pos.X;
            ny = Pos.Y;
            Vel = Vec2.Zero;
            LastMove = MoveResult.Edge;
        }
        Pos = new Vec2(nx, ny);
        if (!MathX.IsFinite(Pos.X) || !MathX.IsFinite(Pos.Y)) Rescue();
    }

    private void MoveHorizontal(double dx)
    {
        var b = World.Bounds;
        double nx = Pos.X + dx;
        if (nx - HalfWidth < b.Left) { nx = b.Left + HalfWidth; LastMove = MoveResult.Wall; }
        if (nx + HalfWidth > b.Right) { nx = b.Right - HalfWidth; LastMove = MoveResult.Wall; }

        double hw = HalfWidth * 0.8;
        var oldRect = new RectD(Pos.X - hw, Pos.Y - BodyHeight * 0.9, Pos.X + hw, Pos.Y - 1);
        var newRect = new RectD(nx - hw, Pos.Y - BodyHeight * 0.9, nx + hw, Pos.Y - 1);
        foreach (var o in World.Obstacles)
        {
            if (newRect.Intersects(o) && !oldRect.Intersects(o))
            {
                LastMove = MoveResult.Blocked;
                BlockedBy = o;
                return;
            }
        }
        if (CrossesLimit(nx, Pos.Y))
        {
            LastMove = MoveResult.Edge;
            return;
        }
        if (Motor.Kind == MotorKind.Walk && !Motor.AllowDrop && World.FindSupport(nx, Pos.Y, 3) == null)
        {
            LastMove = MoveResult.Edge;
            return;
        }
        if (TryBump(nx))
        {
            // 撞到前面的寵物：這一步不走（滑行型稍微彈回來）
            LastMove = MoveResult.Bumped;
            if (Def.Movement.Mode == MoveMode.Slide) Vel = Vel with { X = -Vel.X * 0.25 };
            return;
        }
        Pos = Pos with { X = nx };
    }

    private void Land(Platform p)
    {
        double impact = Vel.Y / Scale;
        // 從很高的地方驚慌地掉下來：落地後頭暈一下
        _ouch = _thrown && impact > 380 && Def.Clip("dizzy") != null;
        Grounded = true;
        Ground = p;
        Vel = new Vec2(Def.Movement.Mode == MoveMode.Slide ? Vel.X * 0.4 : 0, 0);
        _thrown = false;
        Rig.AddJiggle(Math.Clamp(impact / 900, 0.05, 0.5) * Math.Sqrt(Def.Movement.Weight));
        SquashNeighbors(p);
        if (Def.Clip("land") is { } c)
        {
            Anim.Play(c, true);
            _landing = true;
            _landingTime = 0;
        }
        else if (_airInterrupt)
        {
            _airInterrupt = false;
            Brain.Interrupt(this);
        }
    }

    /// <summary>出了問題（App 更新這隻寵物一直失敗）時重新開始：停掉在做的事，放到附近的地板上。</summary>
    public void Recover()
    {
        Dragged = false;
        Asleep = false;
        Brain.Interrupt(this);
        Rescue();
    }

    private void Rescue()
    {
        ClearCling();
        PlaceOnFloor(MathX.ClampOrMiddle(Pos.X, World.Bounds.Left + 100, World.Bounds.Right - 100));
        _airInterrupt = false;
        _landing = false;
        _thrown = false;
        Brain.Interrupt(this);
    }

    private void UpdatePetting(double dt)
    {
        var w = World;
        _petAccum = Math.Max(0, _petAccum - dt * 25 * Scale);
        if (w.CursorKnown && !w.MouseButtonDown && !Dragged && !InTheWay) // 讓路時滑鼠穿透，不能摸
        {
            var r = BodyRect.Inflate(4 * Scale, 2 * Scale);
            if (r.Contains(w.Cursor.X, w.Cursor.Y) && r.Contains(_lastCursor.X, _lastCursor.Y))
                _petAccum += Math.Abs(w.Cursor.X - _lastCursor.X) + Math.Abs(w.Cursor.Y - _lastCursor.Y) * 0.5;
            _lastCursor = w.Cursor;
        }
        bool was = BeingPetted;
        if (_petAccum > 22 * Scale) _petHold = 0.6;
        _petHold -= dt;
        BeingPetted = _petHold > 0;
        if (BeingPetted && !was && !Asleep && !ForcedSleep && !IsBusyInAir && Brain.CurrentName != "petted")
            Brain.Run(this, new PettedBehavior());
    }

    /// <summary>滑鼠在附近時轉身看它（給待機行為呼叫）。</summary>
    public void FaceCursorIfNear()
    {
        var w = World;
        if (!w.CursorKnown || Asleep) return;
        double dx = w.Cursor.X - Pos.X;
        if (Math.Abs(dx) > HalfWidth * 1.5 && Math.Abs(dx) < 160 * Scale && Math.Abs(w.Cursor.Y - Pos.Y) < 160 * Scale)
            Facing = Math.Sign(dx);
    }

    public Vec2 PickFloatPoint(double distance)
    {
        var b = World.Bounds;
        double x = MathX.ClampOrMiddle(Pos.X + Rng.Sign() * distance, b.Left + HalfWidth * 2, b.Right - HalfWidth * 2);
        var below = World.PlatformBelow(x, Pos.Y - 200 * Scale) ?? World.NearestFloor(x);
        if (Rng.Chance(0.5)) below = World.NearestFloor(x);
        double y = below.Top - Rng.Range(Def.Movement.FloatHeight) * Scale;
        return new Vec2(x, Math.Max(b.Top + BodyHeight * 1.5, y));
    }

    // ───────── 姿勢與繪製 ─────────

    private void BuildPose()
    {
        var a = Anim;
        var p = Pose;
        p.SquashX = a.Num("squashX", 1);
        p.SquashY = a.Num("squashY", 1);
        p.Lean = a.Num("lean", 0) * Facing;
        p.Hop = a.Num("hop", 0);
        p.ShiftX = a.Num("shiftX", 0) * Facing;
        p.Wobble = a.Num("wobble", 0);
        p.WobbleSpeed = a.Num("wobbleSpeed", 1.5);
        p.Alpha = a.Num("alpha", 1);
        p.Dissolve = a.Num("dissolve", 1);
        p.FaceY = a.Num("faceY", 0);
        p.LookX = Math.Round(a.Num("lookX", 0)) * Facing;
        p.LookY = Math.Round(a.Num("lookY", 0));
        if (!a.Has("lookX") && !a.Has("lookY") && !Asleep && World.CursorKnown && !Dragged)
        {
            double dx = World.Cursor.X - Pos.X, dy = World.Cursor.Y - (Pos.Y - BodyHeight * 0.5);
            if (Math.Abs(dx) < 120 * Scale && Math.Abs(dy) < 120 * Scale)
            {
                p.LookX = Math.Abs(dx) > HalfWidth * 0.6 ? Math.Sign(dx) : 0;
                p.LookY = dy < -BodyHeight ? -1 : dy > BodyHeight * 0.4 ? 1 : 0;
            }
        }
        p.Eyes = a.Str("eyes") ?? Def.Face.DefaultEyes;
        p.Mouth = a.Str("mouth") ?? Def.Face.DefaultMouth;
        p.Blush = a.Str("blush") is { } bl ? bl == "on" : Def.Face.BlushAlways || (BeingPetted && Asleep);
        p.AccVariants.Clear();
        foreach (var acc in Def.Accessories)
            if (a.Str("acc." + acc.Id) is { } v) p.AccVariants[acc.Id] = v;

        if (Grounded || Dragged || Clinging || Scripted) p.GroundGap = Grounded ? 0 : 99;
        else
        {
            var below = World.PlatformBelow(Pos.X, Pos.Y);
            p.GroundGap = below == null ? 99 : (below.Top - Pos.Y) / Scale;
        }
        p.ShowShadow = !Dragged && !Clinging && !Scripted;
    }

    public void Render(PixelCanvas canvas)
    {
        canvas.Clear();
        Rig.Render(canvas, Pose, Fx, WorldArt);
    }

    private void OnClipEvent(ClipEvent e)
    {
        if (e.Jiggle != 0) Rig.AddJiggle(e.Jiggle);
        if (e.Sway != 0) Rig.AddSway(e.Sway * Facing);
        if (e.Fx != null) SpawnFx(e.Fx);
    }

    public void SpawnFx(string name)
    {
        if (!Def.Effects.TryGetValue(name, out var fx)) return;
        var g = Rig.Geometry(Pose);
        var anchor = Rig.AnchorPoint(fx.Anchor, g, Pose);
        Fx.Spawn(fx, anchor, Facing, WorldArt);
    }

    private void ResetAmbient()
    {
        for (int i = 0; i < Def.Ambient.Count && i < _ambientTimers.Length; i++)
            _ambientTimers[i] = Rng.Range(Def.Ambient[i].Every);
    }

    private void UpdateAmbient(double dt)
    {
        for (int i = 0; i < Def.Ambient.Count && i < _ambientTimers.Length; i++)
        {
            var a = Def.Ambient[i];
            _ambientTimers[i] -= dt;
            if (_ambientTimers[i] > 0) continue;
            _ambientTimers[i] = Rng.Range(a.Every);
            if (Asleep && !a.WhileSleeping) continue;
            if (a.Clips.Count > 0 && (Anim.Current == null || !a.Clips.Contains(Anim.Current.Name))) continue;
            SpawnFx(a.Fx);
        }
    }

    public override string ToString() => $"{Def.Id}#{Id} {Pos} {(Grounded ? "ground" : Clinging ? "wall" : Scripted ? "script" : "air")} {Brain.CurrentName} {Anim.Current?.Name}";
}

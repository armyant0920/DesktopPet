using DesktopPet.App.Platform;
using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App.UI;

/// <summary>一隻桌面寵物 = 模擬（Pet）+ 畫布 + 分層視窗 + 滑鼠互動。</summary>
internal sealed class PetHost : IDisposable
{
    public Pet Pet { get; }
    public AppSettings.PetEntry Entry { get; }
    public PetWindow Window { get; }
    public int PixelScale { get; private set; }
    /// <summary>在工作看板上代表這隻寵物的號碼（每次啟動重新編號）。</summary>
    public int WorkerKey { get; } = Interlocked.Increment(ref _nextWorker);
    /// <summary>臨時小幫手（沒有空的寵物時叫來的；不會存進設定，沒事做一陣子就離開）。</summary>
    public bool Temporary { get; set; }
    private static int _nextWorker;

    private PixelCanvas _canvas;

    /// <summary>使用者對這隻寵物按右鍵。</summary>
    public event Action<PetHost>? MenuRequested;
    /// <summary>有檔案被拖到寵物身上（true）或移開（false）。</summary>
    public event Action<PetHost, bool>? FilesDragHover;
    /// <summary>檔案被放到寵物身上。</summary>
    public event Action<PetHost, string[]>? FilesDropped;
    /// <summary>現在能不能把檔案拖給牠（設定關閉、專注模式時不接受）。</summary>
    public Func<bool> CanAcceptDrop { get; set; } = () => true;
    /// <summary>點了寵物（沒有拖動）。回傳 true = 已經處理（例如切到需要你的視窗），不做平常的反應。</summary>
    public Func<PetHost, bool>? Clicked { get; set; }
    /// <summary>拖著寵物放開時（參數：拋出的速度）。回傳 true = 已經處理（例如住進資料夾），不用再丟出去。</summary>
    public Func<PetHost, Vec2, bool>? Released { get; set; }

    /// <summary>住在資料夾裡、但那個資料夾現在沒開著：視窗藏起來、模擬暫停。</summary>
    public bool Away { get; set; }
    /// <summary>手上的工作所在的視窗（寵物會站上去；0 = 沒有）。</summary>
    public long WorkHandle { get; set; }
    /// <summary>視窗目前是置頂（叫你、被拖著時…），還是緊貼在某個視窗（桌面、家、工作的視窗）的上面。</summary>
    public bool Topmost { get; set; } = true;
    /// <summary>在這個時間之前留在最上層（剛被拖著丟出去、「叫過來」之後）。</summary>
    public double FrontUntil { get; set; } = double.NegativeInfinity;
    /// <summary>上次調整視窗前後順序的時間（避免和其他程式搶來搶去時每一格都調整）。</summary>
    public double ZFixedAt { get; set; } = -1;
    /// <summary>連續幾格更新失敗（太多次就讓寵物重新開始）。</summary>
    public int Failures { get; set; }
    /// <summary>滑鼠從什麼時候開始停在牠（或牠的對話框）上（NaN = 沒有）。</summary>
    public double HoverSince { get; set; } = double.NaN;
    /// <summary>滑鼠最後一次在牠（或牠的對話框）上的時間：離開一下下（移到對話框的途中）還算在上面。</summary>
    public double HoverAt { get; set; } = double.NegativeInfinity;
    /// <summary>住在資料夾裡：從什麼時候開始找不到家（NaN = 家開著）。家只是閃一下不見時不急著回去。</summary>
    public double HomeGoneAt { get; set; } = double.NaN;

    public PetHost(PetDefinition def, World world, AppSettings.PetEntry entry, int pixelScale, int seed)
    {
        Entry = entry;
        PixelScale = pixelScale;
        Pet = new Pet(def, world, pixelScale, seed);
        _canvas = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
        Window = new PetWindow(this);
    }

    public bool IsDragging => Window.Dragging;

    public void SetPixelScale(int scale)
    {
        if (scale == PixelScale) return;
        PixelScale = scale;
        Pet.Scale = scale;
        // 換尺寸後重新找立足點（腳底位置不變）
        Pet.Warp(Pet.Pos);
    }

    public void Reload(PetDefinition def)
    {
        Pet.Reload(def);
        if (_canvas.Width != def.Canvas.Width || _canvas.Height != def.Canvas.Height)
            _canvas = new PixelCanvas(def.Canvas.Width, def.Canvas.Height);
    }

    public void Update(double dt, Vec2 cursor)
    {
        if (Window.Dragging) Pet.DragTo(cursor);
        Pet.Update(dt);
    }

    public void Present(double opacity)
    {
        Pet.Render(_canvas);
        var (x, y) = Pet.CanvasOrigin;
        Window.Present(_canvas, PixelScale, x, y, opacity);
    }

    internal void RaiseReleased(Vec2 velocity)
    {
        bool handled = false;
        try { handled = Released?.Invoke(this, velocity) == true; }
        catch (Exception ex) { Log.Error("放開寵物", ex); }
        if (!handled) Pet.EndDrag(velocity);
    }

    internal void RaiseClick()
    {
        bool handled = false;
        try { handled = Clicked?.Invoke(this) == true; }
        catch (Exception ex) { Log.Error("點寵物", ex); }
        if (!handled) Pet.Click();
    }

    internal void RaiseMenu() => MenuRequested?.Invoke(this);
    internal void RaiseDragHover(bool on) => FilesDragHover?.Invoke(this, on);
    internal void RaiseDropped(string[] files) => FilesDropped?.Invoke(this, files);

    public void Dispose()
    {
        Window.Close();
        Window.Dispose();
    }
}

/// <summary>寵物的視窗：處理點擊、拖曳、拋擲、右鍵選單。</summary>
internal sealed class PetWindow : LayeredWindow
{
    private readonly PetHost _host;
    private bool _pressed;
    private Point _pressPos;
    private readonly Queue<(double T, Vec2 P)> _trail = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    public bool Dragging { get; private set; }

    public PetWindow(PetHost host)
    {
        _host = host;
        Text = host.Pet.Def.Name;
        Cursor = Cursors.Hand;
        AllowDrop = true;
    }

    // ───── 把檔案拖到寵物身上 ─────
    // 寵物只是拿到檔案的路徑（交給流程），不搬也不複製：拖的時候顯示「連結」的游標，
    // 放下時回報「沒有動作」，檔案總管不會對原檔做任何事。

    private static string[]? DroppedFiles(DragEventArgs e)
        => e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        var allowed = e.AllowedEffect;
        if (_host.CanAcceptDrop() && DroppedFiles(e) is { Length: > 0 } && (allowed & (DragDropEffects.Link | DragDropEffects.Copy)) != 0)
        {
            e.Effect = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            _host.RaiseDragHover(true);
        }
        else e.Effect = DragDropEffects.None;
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        _host.RaiseDragHover(false);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        var files = e.Effect != DragDropEffects.None ? DroppedFiles(e) : null;
        e.Effect = DragDropEffects.None;
        _host.RaiseDragHover(false);
        // 等拖放流程結束（檔案總管不再等我們）再處理
        if (files is { Length: > 0 }) BeginInvoke(() => _host.RaiseDropped(files));
    }

    private static Vec2 CursorNow()
    {
        var p = Control.MousePosition;
        return new Vec2(p.X, p.Y);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _pressed = true;
        _pressPos = Control.MousePosition;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_pressed) return;
        var p = Control.MousePosition;
        var drag = SystemInformation.DragSize;
        if (!Dragging && (Math.Abs(p.X - _pressPos.X) > drag.Width || Math.Abs(p.Y - _pressPos.Y) > drag.Height))
        {
            Dragging = true;
            _trail.Clear();
            _host.Pet.BeginDrag(CursorNow());
        }
        if (Dragging) Track();
    }

    private void Track()
    {
        double t = _clock.Elapsed.TotalSeconds;
        _trail.Enqueue((t, CursorNow()));
        while (_trail.Count > 2 && t - _trail.Peek().T > 0.09) _trail.Dequeue();
    }

    /// <summary>放開時的拋擲速度（最近約 0.1 秒的平均滑鼠速度）。</summary>
    private Vec2 ThrowVelocity()
    {
        // 停住不動一陣子才放開 = 輕輕放下
        if (_trail.Count == 0 || _clock.Elapsed.TotalSeconds - _trail.Last().T > 0.1) return Vec2.Zero;
        Track();
        if (_trail.Count < 2) return Vec2.Zero;
        var first = _trail.Peek();
        var last = _trail.Last();
        double dt = last.T - first.T;
        return dt < 0.005 ? Vec2.Zero : (last.P - first.P) / dt;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right)
        {
            _host.RaiseMenu();
            return;
        }
        if (e.Button != MouseButtons.Left || !_pressed) return;
        _pressed = false;
        bool wasDragging = Dragging;
        Dragging = false;
        var velocity = wasDragging ? ThrowVelocity() : Vec2.Zero;
        Capture = false;
        if (wasDragging) _host.RaiseReleased(velocity);
        else _host.RaiseClick();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        // 拖曳中途失去滑鼠（例如跳出系統對話框）：輕輕放下
        _pressed = false;
        if (Dragging)
        {
            Dragging = false;
            _host.Pet.EndDrag(Vec2.Zero);
        }
    }
}

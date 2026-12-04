using System.Diagnostics;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 影格節拍器：背景執行緒用高解析度計時器固定間隔醒來，再把「該畫下一格了」丟回 UI 執行緒。
/// WinForms Timer 的解析度只有約 15.6ms，不夠平順；
/// 也不用 DwmFlush（畫面沒有其他變化時 DWM 不會合成，會卡住很久）。
/// 上一格還沒處理完就不會再丟，所以不會塞爆訊息佇列。
/// </summary>
internal sealed class FramePacer : IDisposable
{
    public const int WM_TICK = WM_APP + 1;

    private readonly IntPtr _target;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _enabled = new(true);
    private volatile bool _running = true;
    private int _pending;
    private double _minInterval = 1.0 / 60;

    public FramePacer(IntPtr targetHwnd)
    {
        _target = targetHwnd;
        _thread = new Thread(Run) { IsBackground = true, Name = "FramePacer", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>每秒最多幾格。</summary>
    public double MaxFps
    {
        get => 1 / _minInterval;
        set => _minInterval = 1 / Math.Clamp(value, 5, 240);
    }

    public bool Enabled
    {
        get => _enabled.IsSet;
        set { if (value) _enabled.Set(); else _enabled.Reset(); }
    }

    public void Start() => _thread.Start();

    /// <summary>UI 執行緒處理完一格後呼叫。</summary>
    public void Ack() => Interlocked.Exchange(ref _pending, 0);

    private void Run()
    {
        // Windows 10 1803+ 有高解析度計時器；舊系統退回 timeBeginPeriod(1) + Sleep
        IntPtr timer = IntPtr.Zero;
        bool raisedResolution = false;
        try { timer = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS); }
        catch (EntryPointNotFoundException) { }
        if (timer == IntPtr.Zero)
        {
            try { raisedResolution = timeBeginPeriod(1) == 0; } catch (DllNotFoundException) { }
            Log.Info("高解析度計時器不可用，改用 Sleep");
        }

        var sw = Stopwatch.StartNew();
        double next = 0;
        try
        {
            while (_running)
            {
                if (!_enabled.IsSet)
                {
                    _enabled.Wait();
                    next = sw.Elapsed.TotalSeconds;
                }
                if (!_running) break;

                double interval = _minInterval;
                next += interval;
                double now = sw.Elapsed.TotalSeconds;
                if (next < now - interval) next = now + interval; // 落後太多（電腦休眠、卡頓）就重新對齊
                double wait = next - now;
                if (wait > 0) Wait(timer, wait);

                if (Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
                    PostMessage(_target, WM_TICK, IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally
        {
            if (timer != IntPtr.Zero) CloseHandle(timer);
            if (raisedResolution) timeEndPeriod(1);
        }
    }

    private static void Wait(IntPtr timer, double seconds)
    {
        if (timer != IntPtr.Zero)
        {
            long due = -(long)(seconds * 10_000_000); // 負值 = 相對時間，單位 100ns
            if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                WaitForSingleObject(timer, 1000);
                return;
            }
        }
        Thread.Sleep(Math.Max(1, (int)(seconds * 1000)));
    }

    public void Dispose()
    {
        _running = false;
        _enabled.Set();
        if (_thread.IsAlive) _thread.Join(500);
        _enabled.Dispose();
    }
}

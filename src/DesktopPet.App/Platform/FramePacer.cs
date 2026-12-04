using System.Diagnostics;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 影格節拍器：背景執行緒跟著螢幕合成（DwmFlush ≈ 垂直同步）醒來，
/// 再把「該畫下一格了」丟回 UI 執行緒。比 WinForms Timer（解析度約 15.6ms）平順得多。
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
        var sw = Stopwatch.StartNew();
        double last = 0;
        while (_running)
        {
            _enabled.Wait();
            if (!_running) break;
            double before = sw.Elapsed.TotalSeconds;
            bool flushed = false;
            try { flushed = DwmFlush() == 0; } catch (DllNotFoundException) { }
            double now = sw.Elapsed.TotalSeconds;
            // DwmFlush 沒有等待（例如螢幕鎖定、遠端桌面）時，改用 Sleep，避免空轉吃 CPU
            if (!flushed || now - before < 0.002)
            {
                int ms = (int)Math.Max(1, (_minInterval - (now - last)) * 1000);
                Thread.Sleep(ms);
                now = sw.Elapsed.TotalSeconds;
            }
            if (now - last < _minInterval * 0.85) continue;
            last = now;
            if (Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
                PostMessage(_target, WM_TICK, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        _running = false;
        _enabled.Set();
        if (_thread.IsAlive) _thread.Join(500);
        _enabled.Dispose();
    }
}

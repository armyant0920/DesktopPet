using System.Runtime.InteropServices;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 記下「最後一次捲動滑鼠滾輪」的時間，讓打字偵測分得出「在打字」和「在捲動」
/// （兩者在系統的「最後一次輸入時間」看起來一樣：滑鼠沒動、按鈕沒按）。
/// <para>
/// 用滑鼠的原始輸入（Raw Input）在自己的背景執行緒收：只看滾輪的旗標，不收鍵盤、不裝掛鉤、
/// 不會拖慢任何程式的輸入。註冊失敗時什麼都不做（捲動會像以前一樣被當成打字）。
/// </para>
/// </summary>
internal sealed class WheelWatcher : IDisposable
{
    private int _lastWheel;       // Environment.TickCount（和 GetLastInputInfo 同一個時鐘）
    private volatile bool _seen;  // 收過任何滾輪事件
    private uint _threadId;
    private Thread? _thread;

    /// <summary>原始輸入註冊成功、正在收。</summary>
    public bool Running { get; private set; }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "DesktopPet 滾輪" };
        _thread.Start();
    }

    /// <summary>tick（GetLastInputInfo 的時間）那一次輸入是不是捲動滾輪。</summary>
    public bool WasWheel(uint tick)
    {
        if (!_seen) return false;
        int diff = (int)(tick - (uint)Volatile.Read(ref _lastWheel));
        // 我們收到原始輸入的時間會比輸入本身晚一點點
        return diff is > -400 and < 150;
    }

    private void Loop()
    {
        Sink? sink = null;
        try
        {
            _threadId = GetCurrentThreadId();
            sink = new Sink(this);
            sink.CreateHandle(new CreateParams { Caption = "DesktopPet wheel" });
            var dev = new[]
            {
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_INPUTSINK, hwndTarget = sink.Handle },
            };
            if (!RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                Log.Warn($"沒辦法分辨捲動和打字（RegisterRawInputDevices 失敗：{Marshal.GetLastWin32Error()}）");
                return;
            }
            Running = true;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            Log.Error("滾輪偵測", ex);
        }
        finally
        {
            Running = false;
            try { sink?.DestroyHandle(); } catch { }
        }
    }

    private unsafe void OnInput(IntPtr hRaw)
    {
        // RAWINPUT = 標頭 + RAWMOUSE（usFlags、對齊、usButtonFlags…）；64 位元組一定放得下
        const int Size = 64;
        byte* buf = stackalloc byte[Size];
        uint size = Size;
        uint header = (uint)sizeof(RAWINPUTHEADER);
        uint got = GetRawInputData(hRaw, RID_INPUT, buf, ref size, header);
        if (got == uint.MaxValue || got < header + 8) return;
        if (((RAWINPUTHEADER*)buf)->dwType != RIM_TYPEMOUSE) return;
        ushort flags = *(ushort*)(buf + header + 4); // RAWMOUSE.usButtonFlags
        if ((flags & (RI_MOUSE_WHEEL | RI_MOUSE_HWHEEL)) == 0) return;
        Volatile.Write(ref _lastWheel, Environment.TickCount);
        _seen = true;
    }

    public void Dispose()
    {
        if (_thread == null) return;
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread = null;
    }

    /// <summary>收原始輸入的隱形視窗。</summary>
    private sealed class Sink : NativeWindow
    {
        private readonly WheelWatcher _owner;
        public Sink(WheelWatcher owner) => _owner = owner;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
            {
                try { _owner.OnInput(m.LParam); }
                catch { /* 讀不到就算了 */ }
            }
            base.WndProc(ref m); // WM_INPUT 也要交給 DefWindowProc 清理
        }
    }
}

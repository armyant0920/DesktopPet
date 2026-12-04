using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// 看不見的「訊息專用視窗」：接收影格節拍、全域快捷鍵，以及第二個執行個體傳來的「顯示寵物」請求。
/// </summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    public const string Caption = "DesktopPet.MessageWindow";
    public const int WM_SHOW_REQUEST = WM_APP + 2;

    public event Action? Tick;
    public event Action<int>? Hotkey;
    public event Action? ShowRequested;

    public MessageWindow()
    {
        CreateHandle(new CreateParams { Caption = Caption, Parent = HWND_MESSAGE });
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case FramePacer.WM_TICK:
                Tick?.Invoke();
                return;
            case WM_HOTKEY:
                Hotkey?.Invoke((int)m.WParam);
                return;
            case WM_SHOW_REQUEST:
                ShowRequested?.Invoke();
                return;
        }
        base.WndProc(ref m);
    }

    /// <summary>通知已經在執行的那一份程式把寵物叫出來。</summary>
    public static bool SignalExistingInstance()
    {
        var hwnd = FindWindowEx(HWND_MESSAGE, IntPtr.Zero, null, Caption);
        return hwnd != IntPtr.Zero && PostMessage(hwnd, WM_SHOW_REQUEST, IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose() => DestroyHandle();
}

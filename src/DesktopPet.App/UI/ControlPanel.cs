using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DesktopPet.App.UI;

/// <summary>
/// 系統匣的控制面板：點系統匣圖示時從右下角彈出，點別的地方就收回去（釘住的話留著，可以拖動）。
/// 內容是 App 自己帶的 HTML（<see cref="AppPaths.Panel"/>），用 WebView2 顯示。
/// <list type="bullet">
/// <item>只顯示自己的網頁：導航到別的地方、開新視窗一律擋掉；不開放主機物件給網頁。</item>
/// <item>網頁只能送「按了哪個按鈕」（<see cref="MessageReceived"/>，由 <c>PanelProtocol.Parse</c> 檢查），要做什麼由 App 決定。</item>
/// </list>
/// WebView2 執行階段（Windows 10/11 內建）不能用時發出 <see cref="Failed"/>，App 改用原本的選單。
/// </summary>
internal sealed class ControlPanel : Form
{
    private const string HostName = "panel.desktoppet.local";
    private static readonly string Origin = $"https://{HostName}/";

    private readonly WebView2 _web;
    private bool _ready;
    private readonly List<string> _queue = new();
    private bool _pinned;

    /// <summary>網頁送來的訊息（原始 JSON 字串，在 UI 執行緒上）。</summary>
    public event Action<string>? MessageReceived;
    /// <summary>WebView2 不能用（沒有執行階段、初始化失敗）：參數是原因。</summary>
    public event Action<string>? Failed;
    /// <summary>藏起來的時間（<see cref="Environment.TickCount64"/>）：點系統匣圖示收起面板時，不要馬上又打開。</summary>
    public long HiddenAt { get; private set; }

    /// <summary>這個程式的架構用的 WebView2Loader.dll 所在的資料夾（找不到 = null，交給 WebView2 自己找）。</summary>
    private static string? LoaderFolder()
    {
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X86 => "win-x86",
            Architecture.Arm64 => "win-arm64",
            _ => "win-x64",
        };
        var dir = Path.Combine(AppContext.BaseDirectory, "runtimes", arch);
        return File.Exists(Path.Combine(dir, "WebView2Loader.dll")) ? dir : null;
    }

    private static bool _loaderSet;

    /// <summary>告訴 WebView2 去哪裡找 Loader（只能在第一次用 WebView2 之前設一次）。</summary>
    private static void UseOwnLoader()
    {
        if (_loaderSet) return;
        _loaderSet = true;
        try
        {
            if (LoaderFolder() is { } loader) CoreWebView2Environment.SetLoaderDllFolderPath(loader);
        }
        catch (Exception ex) { Log.Warn("WebView2Loader 的位置：" + ex.Message); }
    }

    /// <summary>電腦上有沒有 WebView2 執行階段。</summary>
    public static string? RuntimeMissing()
    {
        UseOwnLoader();
        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public ControlPanel()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        KeyPreview = true;
        Text = "DesktopPet";
        BackColor = Color.FromArgb(255, 253, 246);
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(_web);
        Location = new Point(-32000, -32000);
        _ = InitAsync();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Windows 11：圓角
        try
        {
            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        }
        catch { /* Windows 10 沒有：方角 */ }
    }

    private async Task InitAsync()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.WebViewData);
            UseOwnLoader();
            var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreHostObjectsAllowed = false;
            s.IsWebMessageEnabled = true;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false; // 不要 F5 重新整理、Ctrl+P 列印…
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
#if DEBUG
            s.AreDevToolsEnabled = true;
#else
            s.AreDevToolsEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(HostName, AppPaths.Panel, CoreWebView2HostResourceAccessKind.Deny);
            // 只顯示自己的網頁
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += (_, e) =>
            {
                if (!e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
                string? msg;
                try { msg = e.TryGetWebMessageAsString(); }
                catch (ArgumentException) { return; } // 不是字串
                if (msg != null) MessageReceived?.Invoke(msg);
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess)
                {
                    Log.Warn($"控制面板的網頁載入失敗：{e.WebErrorStatus}（{AppPaths.Panel}）");
                    return;
                }
                _ready = true;
                foreach (var m in _queue) core.PostWebMessageAsJson(m);
                _queue.Clear();
            };
            if (!File.Exists(Path.Combine(AppPaths.Panel, "index.html")))
                throw new FileNotFoundException("找不到控制面板的網頁：" + Path.Combine(AppPaths.Panel, "index.html"));
            core.Navigate(Origin + "index.html");
        }
        catch (Exception ex)
        {
            Log.Error("控制面板（WebView2）", ex);
            Failed?.Invoke(ex.Message);
        }
    }

    /// <summary>送一則訊息給網頁（JSON）；網頁還沒載入好就先排著。</summary>
    public void Post(string json)
    {
        if (IsDisposed) return;
        if (!_ready || _web.CoreWebView2 == null)
        {
            if (_queue.Count > 20) _queue.RemoveAt(0);
            _queue.Add(json);
            return;
        }
        try { _web.CoreWebView2.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Warn("控制面板：送不出去：" + ex.Message); }
    }

    /// <summary>釘住：點別的地方不會收起來，可以拖動標題列。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pinned
    {
        get => _pinned;
        set
        {
            _pinned = value;
            // 釘住時不要擋在所有視窗前面（像一般的小視窗）；彈出時在最上面
            TopMost = !value;
        }
    }

    /// <summary>在系統匣（<paramref name="anchor"/> = 點的位置）旁邊打開。</summary>
    public void ShowNear(Point anchor)
    {
        float dpi = DeviceDpi / 96f;
        var size = new Size((int)(380 * dpi), (int)(580 * dpi));
        var screen = Screen.FromPoint(anchor);
        var work = screen.WorkingArea;
        var bounds = screen.Bounds;
        int gap = (int)(10 * dpi);
        size = new Size(Math.Min(size.Width, work.Width - gap * 2), Math.Min(size.Height, work.Height - gap * 2));
        int x, y;
        // 工作列在哪一邊：面板貼著它、靠近點的位置
        if (work.Left > bounds.Left) x = work.Left + gap;                        // 工作列在左邊
        else if (work.Right < bounds.Right) x = work.Right - size.Width - gap;   // 右邊
        else x = Math.Clamp(anchor.X - size.Width + (int)(60 * dpi), work.Left + gap, work.Right - size.Width - gap);
        if (work.Top > bounds.Top) y = work.Top + gap;                          // 上面
        else if (work.Bottom < bounds.Bottom) y = work.Bottom - size.Height - gap; // 下面（一般）
        else y = Math.Clamp(anchor.Y - size.Height / 2, work.Top + gap, work.Bottom - size.Height - gap);
        if (!Pinned || !Visible) Bounds = new Rectangle(new Point(x, y), size);
        if (!Visible) Show();
        Activate();
        _web.Focus();
    }

    public void HidePanel()
    {
        if (!Visible) return;
        Hide();
        HiddenAt = Environment.TickCount64;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // 點到別的地方：收起來（釘住的不收）
        // （網頁在另一個行程裡：用前景視窗判斷，點網頁裡面不算離開）
        if (!Pinned) BeginInvoke(() => { if (Platform.Native.GetForegroundWindow() != Handle) HidePanel(); });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 = 收起來，下次再用
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HidePanel();
        }
        base.OnFormClosing(e);
    }

    /// <summary>拖動面板（網頁的標題列按下滑鼠時）。</summary>
    public void BeginDrag()
    {
        if (!Pinned) return;
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    private const int CS_DROPSHADOW = 0x00020000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}

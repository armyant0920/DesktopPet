using System.Reflection;
using System.Text.Json.Nodes;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Features;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Panel;

namespace DesktopPet.App;

/// <summary>
/// 系統匣的控制面板：左鍵點系統匣圖示 → 從右下角彈出（<see cref="ControlPanel"/>，HTML），點別的地方就收回去。
/// 首頁是常用的開關（顯示寵物、專注模式、叫過來、搜尋、保持電腦醒著）和等你看的工作；工作分頁是所有工作的即時清單，
/// 展開一份就能看到小卡的內容、按小卡的按鈕。右鍵點圖示仍然是原本的完整選單。
/// 訊息格式與檢查在 Core 的 <see cref="PanelProtocol"/>：面板只能送「按了哪個按鈕」，要做什麼在這裡決定。
/// </summary>
internal sealed partial class PetApp
{
    private ControlPanel? _panel;
    /// <summary>WebView2 不能用的原因（null = 可以用）：改用原本的選單。</summary>
    private string? _panelBroken;
    private bool _panelPinned;
    /// <summary>面板裡展開的工作（看著它的時候，負責的寵物停下來等）。</summary>
    private string? _panelOpenKey;
    /// <summary>上次送給面板的狀態（沒變就不送）。</summary>
    private string? _panelLast;
    private readonly Dictionary<string, string> _panelThumbs = new();
    /// <summary>面板收起來多久之後把 WebView2 關掉（省記憶體；下次打開再建立）。</summary>
    private const double PanelReleaseSeconds = 180;

    private bool PanelVisible => _panel is { IsDisposed: false, Visible: true };

    /// <summary>左鍵點系統匣圖示：打開／收起控制面板。</summary>
    private void TogglePanel()
    {
        if (_panelBroken != null)
        {
            ShowTrayMenu();
            return;
        }
        if (PanelVisible)
        {
            if (_panelPinned) _panel!.ShowNear(Control.MousePosition); // 釘住的：拉到前面
            else _panel!.HidePanel();
            return;
        }
        // 剛剛因為點了系統匣圖示（面板失去焦點）才收起來的：這一下是要收起來，不是再打開
        if (_panel is { IsDisposed: false } p && Environment.TickCount64 - p.HiddenAt < 300) return;
        ShowPanel();
    }

    private void ShowPanel()
    {
        if (_panelBroken != null)
        {
            ShowTrayMenu();
            return;
        }
        if (_panel == null || _panel.IsDisposed)
        {
            if (ControlPanel.RuntimeMissing() is { } why)
            {
                PanelFailed(why);
                return;
            }
            var panel = new ControlPanel { Pinned = _panelPinned };
            panel.MessageReceived += OnPanelMessage;
            panel.Failed += PanelFailed;
            _panel = panel;
            _panelLast = null;
        }
        _awakeIgnored = PowerRequest.IgnoredBecause(OnBattery());
        PushPanel(force: true);
        _panel.ShowNear(Control.MousePosition);
    }

    private void HidePanel()
    {
        if (PanelVisible && !_panelPinned) _panel!.HidePanel();
    }

    private void PanelFailed(string why)
    {
        Log.Warn("控制面板沒辦法用（改用原本的選單）：" + why);
        _panelBroken = why;
        var p = _panel;
        _panel = null;
        try { p?.Dispose(); } catch { }
        ShowBalloon("控制面板沒辦法打開",
            "這台電腦的 WebView2 執行階段不能用，先改用原本的選單。可以到 Microsoft 的網站安裝「WebView2 Runtime」，再重新開啟 DesktopPet。",
            ToolTipIcon.Warning);
        ShowTrayMenu();
    }

    /// <summary>原本的完整選單（系統匣右鍵的那個），從程式打開。</summary>
    private void ShowTrayMenu()
    {
        try
        {
            // NotifyIcon 自己打開選單的方式（會先讓選單取得焦點，點外面時才會關掉）
            typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(_tray, null);
        }
        catch (Exception ex)
        {
            Log.Error("打開系統匣選單", ex);
            _trayMenu.Show(Control.MousePosition);
        }
    }

    /// <summary>每秒（工作計時器）：面板開著就更新內容；收起來很久就關掉 WebView2。</summary>
    private void PanelTick()
    {
        if (_panel is not { IsDisposed: false } p) return;
        if (p.Visible)
        {
            PushPanel(force: false);
            return;
        }
        if (_panelOpenKey != null) _panelOpenKey = null;
        if (Environment.TickCount64 - p.HiddenAt > PanelReleaseSeconds * 1000)
        {
            _panel = null;
            p.Dispose();
        }
    }

    private void ShutdownPanel()
    {
        _panel?.Dispose();
        _panel = null;
    }

    // ───────── 狀態 → 面板 ─────────

    private void PushPanel(bool force)
    {
        if (_panel is not { IsDisposed: false } p) return;
        string json;
        try { json = PanelState().ToJsonString(); }
        catch (Exception ex)
        {
            Log.Error("控制面板的狀態", ex);
            return;
        }
        if (!force && json == _panelLast) return;
        _panelLast = json;
        p.Post(json);
    }

    private JsonObject PanelState()
    {
        var now = DateTime.Now;
        var jobs = new JsonArray();
        foreach (var j in PanelProtocol.Order(_jobs.Jobs).Take(40))
        {
            var host = j.Worker is { } w ? HostOf(w) : null;
            var actions = CardActions(j, host).Select(a => a.Item1).Where(PanelAction);
            jobs.Add(PanelProtocol.JobJson(j, host?.Pet.Def.Name, host != null ? PanelThumb(host.Pet.Def) : null, actions, JobCard.KindName(j.Kind), now));
        }
        var p = _settings.Power;
        var awake = new JsonObject
        {
            ["status"] = _awake.Awake ? $"現在：保持醒著（{_awake.Why}）" : $"現在：{_awake.Why}",
            ["mode"] = KeepAwake.Name(KeepAwake.Parse(p.KeepAwake)),
        };
        if (p.Until is { } until && until > now) awake["until"] = KeepAwake.When(until, now);
        if (_awakeIgnored != null) awake["ignored"] = _awakeIgnored;
        int pets = _pets.Count(h => !h.Temporary);
        return new JsonObject
        {
            ["type"] = "state",
            ["sub"] = $"{pets} 隻寵物" + (_pets.Any(h => h.Temporary) ? $"＋{_pets.Count(h => h.Temporary)} 隻小幫手" : ""),
            ["pinned"] = _panelPinned,
            ["hidden"] = _settings.Hidden,
            ["focus"] = _settings.FocusMode,
            ["awake"] = awake,
            ["memory"] = MemoryPanelState(),
            ["jobs"] = jobs,
        };
    }

    /// <summary>小卡的按鈕裡，面板上用得到的（「收起來」是小卡自己的）。</summary>
    private static bool PanelAction(string label) => label != CloseCard;

    /// <summary>寵物的縮圖（data: 網址，面板只允許這種圖片）。</summary>
    private string? PanelThumb(PetDefinition def)
    {
        if (_panelThumbs.TryGetValue(def.Id, out var url)) return url;
        try
        {
            using var img = IconFactory.Render(def, 64);
            using var ms = new MemoryStream();
            img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception ex)
        {
            Log.Error("控制面板的縮圖：" + def.Id, ex);
            url = null;
        }
        if (url != null) _panelThumbs[def.Id] = url;
        return url;
    }

    // ───────── 面板 → 動作 ─────────

    private void OnPanelMessage(string raw)
    {
        if (_disposed || PanelProtocol.Parse(raw) is not { } c) return;
        try { DoPanelCommand(c); }
        catch (Exception ex) { Log.Error("控制面板：" + c.Name, ex); }
        PushPanel(force: false);
    }

    private void DoPanelCommand(PanelCommand c)
    {
        switch (c.Name)
        {
            case "ready":
                _memTabOn = false; // 網頁剛載入：在首頁
                PushPanel(force: true);
                break;
            case "close":
                _panel?.HidePanel();
                break;
            case "pin":
                _panelPinned = c.Arg == "on";
                if (_panel != null) _panel.Pinned = _panelPinned;
                break;
            case "drag":
                _panel?.BeginDrag();
                break;
            case "toggleHidden":
                SetHidden(!_settings.Hidden);
                break;
            case "toggleFocus":
                SetFocusMode(!_settings.FocusMode);
                break;
            case "summon":
                HidePanel();
                SetHidden(false);
                Summon();
                break;
            case "search":
                HidePanel();
                ShowSearch();
                break;
            case "flows":
                HidePanel();
                ShowFlowManager();
                break;
            case "studio":
                HidePanel();
                ShowStudio();
                break;
            case "menu":
                _panel?.HidePanel();
                ShowTrayMenu();
                break;
            case "keepAwake" when c.Arg is "off" or "flows" or "always":
                SetKeepAwake(KeepAwake.Parse(c.Arg));
                break;
            case "keepAwakeFor":
                switch (c.Arg)
                {
                    case "1h": KeepAwakeUntil(DateTime.Now.AddHours(1)); break;
                    case "4h": KeepAwakeUntil(DateTime.Now.AddHours(4)); break;
                    case "morning": KeepAwakeUntil(KeepAwake.NextMorning(DateTime.Now)); break;
                    case "cancel": KeepAwakeUntil(null); break;
                }
                break;
            case "open":
                if (_jobs.Get(c.Key!) is { } job)
                {
                    _panelOpenKey = job.Key;
                    // 展開 = 看過了（和打開小卡一樣；計時要按「知道了」才算）
                    if (job.Pending && job.Kind != JobKind.Timer) _jobs.Acknowledge(job.Key);
                }
                break;
            case "fold":
                _panelOpenKey = null;
                break;
            case "memory":
                _memTabOn = c.Arg == "on";
                if (_memTabOn) ScanMemory(null);
                break;
            case "memEnd":
                EndProgram(c.Key!);
                break;
            case "memForce":
                ForceEnd(c.Key!);
                break;
            case "memKeep":
                KeepProgram(c.Key!);
                break;
            case "memEndPid":
                EndProcess(c.Key!);
                break;
            case "memAlert" when c.Arg != null:
                SetMemoryAlert(c.Arg);
                break;
            case "jobAction":
                if (_jobs.Get(c.Key!) is { } target)
                {
                    var host = target.Worker is { } w ? HostOf(w) : null;
                    var action = CardActions(target, host).FirstOrDefault(a => a.Item1 == c.Arg && PanelAction(a.Item1));
                    action.Item2?.Invoke();
                }
                break;
        }
    }
}

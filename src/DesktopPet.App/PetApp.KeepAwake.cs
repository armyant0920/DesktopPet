using DesktopPet.App.Platform;
using DesktopPet.Core.Features;

namespace DesktopPet.App;

/// <summary>
/// 保持電腦醒著：有定時或盯資料夾的流程時（或一直、或暫時）跟 Windows 說「先不要睡」，
/// 公司電腦被政策設定成閒置就睡眠時，排程的工作才跑得到。判斷在 Core 的 <see cref="KeepAwake"/>。
/// </summary>
internal sealed partial class PetApp
{
    private readonly PowerRequest _power = new();
    private KeepAwakeDecision _awake = new(false, false, "照 Windows 的設定");
    /// <summary>Windows 會忽略要求的原因（公司政策、電源計畫）；開始保持時、打開選單時看一次。</summary>
    private string? _awakeIgnored;
    private string? _awakeError;
    private ToolStripMenuItem? _miAwake;

    private static bool OnBattery()
    {
        try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
        catch { return false; }
    }

    /// <summary>每秒（工作計時器）：算出現在要不要保持，有變才跟 Windows 說。</summary>
    private void UpdateKeepAwake()
    {
        try
        {
            var p = _settings.Power;
            var now = DateTime.Now;
            if (p.Until is { } u && u <= now)
            {
                p.Until = null;
                Log.Info("保持電腦醒著：暫時保持的時間到了");
            }
            bool battery = OnBattery();
            var d = KeepAwake.Decide(new KeepAwakeInput
            {
                Mode = KeepAwake.Parse(p.KeepAwake),
                Until = p.Until,
                Display = p.KeepDisplayOn,
                OnBatteryToo = p.OnBattery,
                OnBattery = battery,
                Waiting = _flows.Count(f => KeepAwake.NeedsMachine(f, StateOf(f))),
                Running = _flowRuns.Values.Count(r => r.Running),
            }, now);

            if (d.Awake != _awake.Awake || d.Display != _awake.Display)
            {
                if (d.Awake)
                {
                    _awakeIgnored = PowerRequest.IgnoredBecause(battery);
                    Log.Info($"保持電腦醒著：開始（{d.Why}{(d.Display ? "，螢幕也不關" : "")}）"
                             + (_awakeIgnored != null ? "。⚠ " + _awakeIgnored : ""));
                }
                else Log.Info($"保持電腦醒著：結束（{d.Why}）");
            }
            _power.Set(d.Awake, d.Display, "DesktopPet：" + d.Why);
            _awake = d;
            if (_miAwake != null) _miAwake.Checked = d.Awake;
            _awakeError = null;
        }
        catch (Exception ex)
        {
            // 每秒都會跑：同一個錯誤只記一次
            if (_awakeError != ex.Message) Log.Error("保持電腦醒著", ex);
            _awakeError = ex.Message;
        }
    }

    private void ShutdownKeepAwake()
    {
        try { _power.Dispose(); }
        catch (Exception ex) { Log.Error("保持電腦醒著：收回", ex); }
    }

    /// <summary>系統匣的「保持電腦醒著」。</summary>
    private ToolStripMenuItem KeepAwakeTrayMenu()
    {
        _miAwake = new ToolStripMenuItem("保持電腦醒著")
        {
            ToolTipText = "不讓 Windows 閒置一段時間就自己睡著（睡著時定時的流程、排程都不會跑）。",
        };
        _miAwake.DropDownOpening += (_, _) => FillKeepAwakeMenu(_miAwake);
        _miAwake.DropDownItems.Add(new ToolStripMenuItem("…"));
        return _miAwake;
    }

    private void FillKeepAwakeMenu(ToolStripMenuItem menu)
    {
        UpdateKeepAwake();
        var p = _settings.Power;
        var mode = KeepAwake.Parse(p.KeepAwake);
        var now = DateTime.Now;
        _awakeIgnored = PowerRequest.IgnoredBecause(OnBattery());

        menu.DropDownItems.Clear();
        var status = _awake.Awake ? $"現在：保持醒著（{_awake.Why}）" : $"現在：{_awake.Why}";
        menu.DropDownItems.Add(new ToolStripMenuItem(status) { Enabled = false });
        if (_awakeIgnored != null)
            menu.DropDownItems.Add(new ToolStripMenuItem("⚠ " + _awakeIgnored) { Enabled = false });
        menu.DropDownItems.Add(new ToolStripSeparator());

        void Mode(KeepAwakeMode m, string text, string tip)
        {
            var mi = Item(text, () => SetKeepAwake(m));
            mi.Checked = mode == m;
            mi.ToolTipText = tip;
            menu.DropDownItems.Add(mi);
        }
        Mode(KeepAwakeMode.Off, "不要（照 Windows 的電源設定）", "Windows 閒置多久睡著就照 Windows 的設定。");
        Mode(KeepAwakeMode.Flows, "有定時或盯資料夾的流程時（建議）",
            "有啟用的定時、盯資料夾的流程，或流程正在跑時，不讓電腦自己睡著。螢幕照樣會關。");
        Mode(KeepAwakeMode.Always, "一直（DesktopPet 開著時）",
            "給不是流程的東西：內網穿透、別的排程程式、遠端連線…。螢幕照樣會關。");
        menu.DropDownItems.Add(new ToolStripSeparator());

        var morning = KeepAwake.NextMorning(now);
        menu.DropDownItems.Add(Item("暫時保持：接下來 1 小時", () => KeepAwakeUntil(DateTime.Now.AddHours(1))));
        menu.DropDownItems.Add(Item("暫時保持：接下來 4 小時", () => KeepAwakeUntil(DateTime.Now.AddHours(4))));
        menu.DropDownItems.Add(Item($"暫時保持：到{(morning.Date == now.Date ? "今天" : "明天")}早上 9:00",
            () => KeepAwakeUntil(KeepAwake.NextMorning(DateTime.Now))));
        if (p.Until is { } until && until > now)
            menu.DropDownItems.Add(Item($"取消暫時保持（到 {KeepAwake.When(until, now)}）", () => KeepAwakeUntil(null)));
        menu.DropDownItems.Add(new ToolStripSeparator());

        var display = Item("螢幕也不要關", () => { p.KeepDisplayOn = !p.KeepDisplayOn; KeepAwakeChanged(); });
        display.Checked = p.KeepDisplayOn;
        display.ToolTipText = "有些筆電螢幕一關就進入待命，程式跟著停：這時才需要勾。";
        menu.DropDownItems.Add(display);
        var battery = Item("用電池時也保持", () => { p.OnBattery = !p.OnBattery; KeepAwakeChanged(); });
        battery.Checked = p.OnBattery;
        battery.ToolTipText = "關著：拔掉電源就照 Windows 的設定（暫時保持不管這個）。";
        menu.DropDownItems.Add(battery);
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(Item("擋得住哪些、怎麼確認…", ShowKeepAwakeHelp));
    }

    private void SetKeepAwake(KeepAwakeMode mode)
    {
        _settings.Power.KeepAwake = KeepAwake.Name(mode);
        KeepAwakeChanged();
    }

    private void KeepAwakeUntil(DateTime? until)
    {
        _settings.Power.Until = until;
        KeepAwakeChanged();
        if (until != null) ShowBalloon("保持電腦醒著", $"到 {KeepAwake.When(until.Value, DateTime.Now)} 前不讓電腦自己睡著。");
    }

    private void KeepAwakeChanged()
    {
        _settings.Save();
        UpdateKeepAwake();
    }

    private static void ShowKeepAwakeHelp()
    {
        MessageBox.Show(
            "「保持電腦醒著」跟 Windows 說「先不要睡」，擋的是「閒置一段時間就自動睡眠／休眠」。\n\n"
            + "擋不住的：\n"
            + "• 按電源鍵、蓋上筆電、開始功能表的「睡眠」。\n"
            + "• 別的程式或公司的排程直接下「睡眠／休眠／關機」的指令。\n"
            + "• 公司的群組原則關掉了「允許應用程式防止自動睡眠」（選單上會顯示 ⚠）。\n\n"
            + "螢幕照樣會關、照樣會鎖定；有些筆電螢幕一關就進入待命，這時勾「螢幕也不要關」。\n\n"
            + "怎麼確認：用系統管理員開命令提示字元，執行\n"
            + "    powercfg /requests\n"
            + "「SYSTEM」底下應該看得到 DesktopPet.exe 和原因。\n"
            + "DesktopPet 結束時 Windows 會自動收回，不會留下「永遠不睡」。",
            "保持電腦醒著", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}

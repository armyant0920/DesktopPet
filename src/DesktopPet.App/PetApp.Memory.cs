using System.Text.Json.Nodes;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Memory;

namespace DesktopPet.App;

/// <summary>
/// 記憶體與程式：控制面板的「記憶體」分頁（總量、提醒、用最多的程式）、用太多時寵物叫你，
/// 以及「程式與連接埠」視窗（<see cref="ProcessWindow"/>：搜尋、連接埠、強制結束）。
/// 判斷都在 Core 的 <c>Features/Memory/</c>：分組 <see cref="MemoryGroups"/>、什麼時候叫 <see cref="MemoryAlert"/>、
/// 能不能結束 <see cref="EndPolicy"/>、搜尋 <see cref="ProcessQuery"/>。這裡只負責讀 Windows、排時間、寫紀錄。
/// </summary>
internal sealed partial class PetApp
{
    private const string MemoryJobKey = "memory";
    private const string ShowMemoryLabel = "看記憶體";
    internal const string MuteMemoryLabel = "降下來之前不要叫我";
    internal const string MemoryOffLabel = "關掉記憶體提醒";

    private readonly MemoryAlert _memAlert = new();
    private MemoryStatus? _memStatus;
    private DateTime _memStatusAt;
    /// <summary>面板的記憶體分頁開著（開著時才每 2 秒掃描所有行程）。</summary>
    private bool _memTabOn;
    private List<AppGroup>? _memGroups;
    private DateTime _memScannedAt;
    private bool _memScanning;
    private ProcessWindow? _processes;
    private string? _memError;

    private MemoryAlertOptions AlertOptions()
    {
        var m = _settings.Memory;
        return new MemoryAlertOptions
        {
            Enabled = m.Alert,
            Threshold = Math.Clamp(m.Threshold, 50, 99),
            Sustain = TimeSpan.FromSeconds(Math.Clamp(m.SustainSeconds, 5, 600)),
            Cooldown = TimeSpan.FromMinutes(Math.Clamp(m.CooldownMinutes, 1, 1440)),
        };
    }

    /// <summary>每秒（工作計時器）：讀總量、判斷要不要叫你、面板開著時掃描、結束的進度。</summary>
    private void MemoryTick()
    {
        try
        {
            var now = DateTime.Now;
            bool watching = _memTabOn && PanelVisible;
            if (now - _memStatusAt >= TimeSpan.FromSeconds(watching ? 2 : 5) && ProcessMemory.Status() is { } s)
            {
                _memStatus = s;
                _memStatusAt = now;
                var action = _memAlert.Update(s.Percent, now, AlertOptions(), quiet: _settings.FocusMode || _fullscreen);
                if (action == MemoryAlertAction.Raise) ScanMemory(RaiseMemoryJob);
                else if (action == MemoryAlertAction.Clear && _jobs.Get(MemoryJobKey) != null)
                {
                    _jobs.Remove(MemoryJobKey);
                    Log.Info($"記憶體：降回 {MemoryText.Percent(s.Percent)}，收起提醒");
                }
            }
            if (watching && now - _memScannedAt >= TimeSpan.FromSeconds(2)) ScanMemory(null);
            _memError = null;
        }
        catch (Exception ex)
        {
            if (_memError != ex.Message) Log.Error("記憶體", ex);
            _memError = ex.Message;
        }
    }

    /// <summary>在背景掃描所有行程，掃完回到 UI 執行緒。</summary>
    private void ScanMemory(Action? then)
    {
        if (_memScanning)
        {
            if (then != null) _ui.Post(_ => { if (!_disposed) then(); }, null); // 用上一次的結果
            return;
        }
        _memScanning = true;
        _memScannedAt = DateTime.Now;
        int self = Environment.ProcessId;
        Task.Run(() =>
        {
            List<AppGroup>? groups = null;
            try { groups = MemoryGroups.Group(ProcessMemory.Snapshot(), self); }
            catch (Exception ex) { Log.Error("記憶體：讀取行程", ex); }
            _ui.Post(_ =>
            {
                _memScanning = false;
                if (_disposed) return;
                if (groups != null) _memGroups = groups;
                _memScannedAt = DateTime.Now;
                try { then?.Invoke(); }
                catch (Exception ex) { Log.Error("記憶體", ex); }
                if (PanelVisible) PushPanel(force: false);
            }, null);
        });
    }

    private void RaiseMemoryJob()
    {
        if (_memStatus is not { } s) return;
        var groups = (IReadOnlyList<AppGroup>?)_memGroups ?? Array.Empty<AppGroup>();
        var text = MemoryGroups.Summary(s, groups);
        Log.Info("記憶體：叫你，" + text);
        _jobs.Apply(new JobSignal(MemoryJobKey, JobKind.Memory, JobState.NeedsYou)
        {
            Title = "記憶體快不夠了",
            Text = text,
            Detail = MemoryGroups.Detail(s, groups)
                + $"\n\n不想一直收到：按「{MuteMemoryLabel}」（降到 {MuteUntilText()} 以下才會再叫），或「{MemoryOffLabel}」（控制面板的「記憶體」分頁可以再打開）。",
            Pet = "",
            // 同一次很高裡的再提醒：只顯示對話框，寵物不跳起來
            Quiet = _memAlert.Repeat,
        });
    }

    private string MuteUntilText() => MemoryText.Percent(Math.Clamp(_settings.Memory.Threshold, 50, 99) - new MemoryAlertOptions().Rearm);

    private static string? MemoryHint(string label) => label switch
    {
        MuteMemoryLabel => "這一次先不要再叫我：記憶體降下來（低於門檻 5%）之前都不提醒，連衝過 95% 也不叫。降下來之後照常提醒。",
        MemoryOffLabel => "不再提醒記憶體用量。控制面板的「記憶體」分頁可以再打開、或改門檻。",
        _ => null,
    };

    /// <summary>記憶體提醒的小卡按鈕：看是誰用的、這一次先不要叫、整個關掉。</summary>
    private void AddMemoryActions(List<(string, Action)> list)
    {
        void Hide() => _card?.Hide();
        list.Insert(0, (ShowMemoryLabel, () => { Hide(); ShowProcesses(); }));
        list.Add((MuteMemoryLabel, () =>
        {
            _memAlert.Mute();
            _jobs.Remove(MemoryJobKey);
            Log.Info("記憶體：降下來之前不再提醒");
            Hide();
        }));
        list.Add((MemoryOffLabel, () =>
        {
            SetMemoryAlert("off");
            _jobs.Remove(MemoryJobKey);
            Hide();
            ShowBalloon("記憶體提醒關掉了", "要再打開：左鍵點系統匣圖示 → 控制面板的「記憶體」分頁 →「用到多少時叫我」。");
        }));
    }

    /// <summary>打開「程式與連接埠」視窗（系統匣、寵物選單、面板、小卡的「看記憶體」）。<paramref name="search"/> = 先搜尋這個。</summary>
    private void ShowProcesses(string? search = null)
    {
        if (_jobs.Get(MemoryJobKey) is { Pending: true }) _jobs.Acknowledge(MemoryJobKey);
        HidePanel();
        if (_processes is { IsDisposed: false } w)
        {
            if (w.WindowState == FormWindowState.Minimized) w.WindowState = FormWindowState.Normal;
            w.Activate();
            w.SetSearch(search);
            return;
        }
        w = new ProcessWindow();
        w.Killed += OnProcessesKilled;
        w.FormClosed += (_, _) => { if (_processes == w) _processes = null; };
        _processes = w;
        w.Show();
        w.SetSearch(search);
        Native.SetForegroundWindow(w.Handle);
    }

    private void OnProcessesKilled(IReadOnlyList<ProcessSample> targets, int killed)
    {
        Log.Info($"程式與連接埠：強制結束 {killed}/{targets.Count} 個行程（"
                 + string.Join("、", targets.Take(20).Select(p => $"{p.Name} {p.Pid}")) + (targets.Count > 20 ? "…" : "")
                 + $"），約 {MemoryText.Size(targets.Sum(p => p.Bytes))}");
        if (killed > 0) MemoryPet()?.Pet.React("mem_freed", "sparkle", "happy");
    }

    private void SetMemoryAlert(string arg)
    {
        var m = _settings.Memory;
        if (arg == "off") m.Alert = false;
        else if (int.TryParse(arg, out int t) && t is >= 50 and <= 99)
        {
            m.Alert = true;
            m.Threshold = t;
        }
        else return;
        _memAlert.Reset();
        _settings.Save();
        Log.Info("記憶體提醒：" + (m.Alert ? $"{m.Threshold}%" : "關"));
    }

    private PetHost? MemoryPet() => _pets.FirstOrDefault(h => !h.Away && !h.Temporary);

    // ───────── 面板 ─────────

    private JsonObject MemoryPanelState()
    {
        var o = new JsonObject();
        var m = _settings.Memory;
        o["alert"] = m.Alert ? ((int)Math.Round(Math.Clamp(m.Threshold, 50, 99))).ToString() : "off";
        if (_memStatus is { } s)
        {
            var opts = AlertOptions();
            o["status"] = new JsonObject
            {
                ["percent"] = Math.Round(s.Percent, 1),
                ["text"] = $"已用 {MemoryText.Size(s.Used)} / {MemoryText.Size(s.Total)}（{MemoryText.Percent(s.Percent)}）",
                ["sub"] = $"還有 {MemoryText.Size(s.Available)} 可用" + (s.PageFileUsed > 0 ? $"・分頁檔約 {MemoryText.Size(s.PageFileUsed)}" : "")
                          + (m.Alert && _memAlert.Muted ? $"・提醒先停著（降到 {MuteUntilText()} 以下恢復）" : ""),
                ["level"] = s.Percent >= opts.Urgent ? "high" : m.Alert && s.Percent >= opts.Threshold ? "warn" : "ok",
            };
        }
        if (!_memTabOn) return o;
        o["scanned"] = _memGroups != null;
        var groups = new JsonArray();
        foreach (var g in (_memGroups ?? new List<AppGroup>()).Take(10))
            groups.Add(new JsonObject
            {
                ["key"] = g.Key,
                ["title"] = g.Title,
                ["search"] = g.Name + ".exe",
                ["count"] = g.Processes.Count,
                ["size"] = (g.Exact ? "" : "約 ") + MemoryText.Size(g.Bytes),
            });
        o["groups"] = groups;
        return o;
    }
}

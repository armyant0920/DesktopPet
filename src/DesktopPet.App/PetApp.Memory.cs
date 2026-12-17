using System.Text.Json.Nodes;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Memory;

namespace DesktopPet.App;

/// <summary>
/// 記憶體：控制面板的「記憶體」分頁（同一個程式的行程合併成一列）、用太多時寵物叫你、結束你自己的程式。
/// 判斷都在 Core 的 <c>Features/Memory/</c>：分組 <see cref="MemoryGroups"/>、什麼時候叫 <see cref="MemoryAlert"/>、
/// 能不能結束 <see cref="EndPolicy"/>。這裡只負責讀 Windows（<see cref="ProcessMemory"/>）、排時間、結束、寫紀錄。
/// 結束一定是你在面板上按了（而且確認了）才做：先「好好關」（送關閉給它的視窗，程式可以問你要不要存檔），
/// 8 秒後還有沒關掉的才問你要不要強制結束。
/// </summary>
internal sealed partial class PetApp
{
    private const string MemoryJobKey = "memory";
    private const string ShowMemoryLabel = "看記憶體";
    /// <summary>好好關之後等多久才問要不要強制結束。</summary>
    private static readonly TimeSpan PoliteWait = TimeSpan.FromSeconds(8);

    private readonly MemoryAlert _memAlert = new();
    private MemoryStatus? _memStatus;
    private DateTime _memStatusAt;
    /// <summary>面板的記憶體分頁開著（開著時才每 2 秒掃描所有行程）。</summary>
    private bool _memTabOn;
    private List<AppGroup>? _memGroups;
    private DateTime _memScannedAt;
    private bool _memScanning;
    /// <summary>正在結束的程式（程式的 key → 進度）。</summary>
    private readonly Dictionary<string, EndRun> _memEnding = new();
    /// <summary>最近一次結束的結果（顯示在面板上一陣子）。</summary>
    private (string Text, DateTime At)? _memNote;
    private string? _memError;

    private sealed class EndRun
    {
        public required string Title;
        public required List<ProcessSample> Targets;
        public long Bytes;
        public DateTime Started;
        /// <summary>false = 正在好好關；true = 還有沒關掉的，等你決定要不要強制結束。</summary>
        public bool Asking;
        public int Left;
    }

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
            CheckEnding(now);
            if (_memNote is { } n && now - n.At > TimeSpan.FromSeconds(30)) _memNote = null;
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
            Detail = MemoryGroups.Detail(s, groups),
            Pet = "",
        });
    }

    /// <summary>打開控制面板的記憶體分頁（系統匣、寵物選單、小卡的「看記憶體」）。</summary>
    private void ShowMemory()
    {
        ShowPanel();
        if (_panel is not { IsDisposed: false } p) return;
        _memTabOn = true;
        ScanMemory(null);
        p.Post("""{"type":"show","tab":"memory"}""");
        if (_jobs.Get(MemoryJobKey) is { Pending: true }) _jobs.Acknowledge(MemoryJobKey);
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

    // ───────── 結束程式 ─────────

    private AppGroup? MemGroup(string key) => _memGroups?.FirstOrDefault(g => g.Key == key);

    /// <summary>結束一個程式：有視窗的先好好關，沒有視窗的直接結束（面板上已經確認過）。</summary>
    private void EndProgram(string key)
    {
        if (_memEnding.ContainsKey(key) || MemGroup(key) is not { } g) return;
        // 以最新的掃描結果、再檢查一次能不能結束（面板只能指定「哪一組」）
        var targets = g.Endable.Where(p => EndPolicy.CanEnd(p, Environment.ProcessId)).ToList();
        if (targets.Count == 0) return;
        var run = new EndRun { Title = g.Title, Targets = targets, Bytes = targets.Sum(p => p.Bytes), Started = DateTime.Now };
        int windows = targets.Sum(p => p.Windows);
        if (windows > 0)
        {
            int sent = ProcessMemory.CloseWindows(targets);
            Log.Info($"記憶體：好好關「{g.Title}」（{targets.Count} 個行程，{sent} 個視窗，pid {Pids(targets)}）");
            _memEnding[key] = run;
            MemoryPet()?.Pet.React("mem_close", "exclaim", "idle_look");
            return;
        }
        int killed = ProcessMemory.Kill(targets);
        Log.Info($"記憶體：強制結束「{g.Title}」（沒有視窗；{killed}/{targets.Count} 個行程，pid {Pids(targets)}，約 {MemoryText.Size(run.Bytes)}）");
        Ended(run, forced: true);
    }

    /// <summary>好好關之後：全部關掉 = 完成；時間到還有沒關掉的 = 問你要不要強制結束。</summary>
    private void CheckEnding(DateTime now)
    {
        foreach (var (key, run) in _memEnding.ToList())
        {
            if (run.Asking && now - run.Started < TimeSpan.FromMinutes(10)) continue;
            var left = run.Targets.Where(ProcessMemory.StillRunning).ToList();
            if (left.Count == 0)
            {
                _memEnding.Remove(key);
                Log.Info($"記憶體：「{run.Title}」關掉了");
                Ended(run, forced: false);
                continue;
            }
            if (run.Asking)
            {
                _memEnding.Remove(key); // 很久沒決定：算了
                continue;
            }
            if (now - run.Started >= PoliteWait)
            {
                run.Asking = true;
                run.Left = left.Count;
                run.Targets = left;
                Log.Info($"記憶體：「{run.Title}」還有 {left.Count} 個行程沒關掉，問你要不要強制結束");
            }
        }
    }

    private void ForceEnd(string key)
    {
        if (!_memEnding.Remove(key, out var run) || !run.Asking) return;
        int killed = ProcessMemory.Kill(run.Targets.Where(p => EndPolicy.CanEnd(p, Environment.ProcessId)));
        Log.Info($"記憶體：強制結束「{run.Title}」剩下的 {killed}/{run.Targets.Count} 個行程（pid {Pids(run.Targets)}）");
        Ended(run, forced: true);
    }

    private void KeepProgram(string key)
    {
        if (_memEnding.Remove(key, out var run))
            Log.Info($"記憶體：「{run.Title}」不強制結束了");
    }

    /// <summary>強制結束單一個行程（面板展開一個程式之後）。</summary>
    private void EndProcess(string pidText)
    {
        if (!int.TryParse(pidText, out int pid)) return;
        var p = _memGroups?.SelectMany(g => g.Processes).FirstOrDefault(x => x.Pid == pid);
        if (p == null || !EndPolicy.CanEnd(p, Environment.ProcessId)) return;
        int killed = ProcessMemory.Kill(new[] { p });
        Log.Info($"記憶體：強制結束行程 {p.Name}（pid {pid}，約 {MemoryText.Size(p.Bytes)}）：{(killed > 0 ? "成功" : "已經結束或沒有權限")}");
        _memNote = (killed > 0 ? $"結束了 {p.Name}（pid {pid}），空出約 {MemoryText.Size(p.Bytes)}" : $"{p.Name}（pid {pid}）已經結束或沒有權限", DateTime.Now);
        ScanMemory(null);
    }

    private void Ended(EndRun run, bool forced)
    {
        _memNote = ($"{(forced ? "結束" : "關掉")}了 {run.Title}，空出約 {MemoryText.Size(run.Bytes)}", DateTime.Now);
        MemoryPet()?.Pet.React("mem_freed", "sparkle", "happy");
        ScanMemory(null);
    }

    private PetHost? MemoryPet() => _pets.FirstOrDefault(h => !h.Away && !h.Temporary);

    private static string Pids(IEnumerable<ProcessSample> ps)
    {
        var list = ps.Select(p => p.Pid).ToList();
        return string.Join(",", list.Take(12)) + (list.Count > 12 ? $"…（共 {list.Count} 個）" : "");
    }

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
                ["sub"] = $"還有 {MemoryText.Size(s.Available)} 可用" + (s.PageFileUsed > 0 ? $"・分頁檔約 {MemoryText.Size(s.PageFileUsed)}" : ""),
                ["level"] = s.Percent >= opts.Urgent ? "high" : m.Alert && s.Percent >= opts.Threshold ? "warn" : "ok",
            };
        }
        if (_memNote is { } n) o["note"] = n.Text;
        if (!_memTabOn) return o;
        o["scanned"] = _memGroups != null;
        var groups = new JsonArray();
        foreach (var g in (_memGroups ?? new List<AppGroup>()).Take(80))
        {
            var row = new JsonObject
            {
                ["key"] = g.Key,
                ["title"] = g.Title,
                ["name"] = g.Name,
                ["count"] = g.Processes.Count,
                ["size"] = (g.Exact ? "" : "約 ") + MemoryText.Size(g.Bytes),
                ["windows"] = g.Windows,
                ["endable"] = g.Endable.Count,
                ["endSize"] = MemoryText.Size(g.EndableBytes),
            };
            if (g.WhyNot != null) row["whyNot"] = g.WhyNot;
            if (g.Path != null) row["path"] = g.Path;
            if (g.Name.Equals("chrome", StringComparison.OrdinalIgnoreCase) || g.Name.Equals("msedge", StringComparison.OrdinalIgnoreCase))
                row["hint"] = $"想知道哪個分頁最吃記憶體：在 {(g.Name.Equals("chrome", StringComparison.OrdinalIgnoreCase) ? "Chrome" : "Edge")} 按 Shift+Esc";
            if (_memEnding.TryGetValue(g.Key, out var run))
                row["ending"] = run.Asking
                    ? new JsonObject { ["phase"] = "ask", ["left"] = run.Left }
                    : new JsonObject { ["phase"] = "closing" };
            var procs = new JsonArray();
            foreach (var p in g.Processes.Take(40))
            {
                var po = new JsonObject
                {
                    ["pid"] = p.Pid,
                    ["size"] = (p.Exact ? "" : "約 ") + MemoryText.Size(p.Bytes),
                    ["canEnd"] = EndPolicy.CanEnd(p, Environment.ProcessId),
                };
                if (p.WindowTitle != null) po["title"] = p.WindowTitle;
                procs.Add(po);
            }
            row["procs"] = procs;
            if (g.Processes.Count > 40) row["more"] = g.Processes.Count - 40;
            groups.Add(row);
        }
        o["groups"] = groups;
        return o;
    }
}

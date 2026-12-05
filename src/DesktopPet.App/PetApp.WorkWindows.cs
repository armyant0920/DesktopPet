using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Simulation;

namespace DesktopPet.App;

/// <summary>
/// 工作中的寵物站到牠負責的視窗上：Claude Code 的終端機或 VS Code、claude.ai 或盯著的網頁所在的瀏覽器視窗。
/// 工作做完（而且你看過了）就跳下來回到桌面。
/// <list type="bullet">
/// <item>這些視窗不是資料夾視窗，由這裡加進 <see cref="World.Windows"/>（頂邊可以站、兩側可以爬），不需要時拿掉。</item>
/// <item>位置每一格由 <see cref="PollWindows"/> 更新；哪些邊被擋住由掃描執行緒（<see cref="DesktopScanner.WorkWindows"/>）取樣。</item>
/// <item>瀏覽器的分頁沒有視窗 Handle：擴充功能附上視窗的位置與分頁標題（<see cref="WindowHint"/>），這裡對出是哪一個視窗。</item>
/// </list>
/// </summary>
internal sealed partial class PetApp
{
    /// <summary>這一格有寵物在工作的視窗。</summary>
    private readonly HashSet<long> _workHandles = new();
    /// <summary>由這裡加進 World 的視窗（不是資料夾視窗）。</summary>
    private readonly HashSet<long> _addedWork = new();
    /// <summary>瀏覽器工作（key）→ 對到的視窗；同樣的位置提示不重複找。</summary>
    private readonly Dictionary<string, (WindowHint Hint, long Hwnd, double At)> _places = new();
    private long[] _scannerWork = Array.Empty<long>();

    private bool StandOnWorkWindows => _settings.WindowsArePlatforms && _settings.Jobs.StandOnWindows;

    /// <summary>每一格（寵物更新之前）：決定每隻寵物的工作視窗，需要的視窗加進 World、不需要的拿掉。</summary>
    private void SyncWorkWindows(double now)
    {
        _workHandles.Clear();
        foreach (var h in _pets)
        {
            h.WorkHandle = StandOnWorkWindows ? WorkWindowOf(h, now) : 0;
            if (h.WorkHandle != 0) _workHandles.Add(h.WorkHandle);
        }

        List<WindowSurface>? add = null;
        foreach (var hwnd in _workHandles)
            if (_world.FindWindow(hwnd) == null && NewWorkSurface((IntPtr)hwnd) is { } w)
                (add ??= new()).Add(w);
        bool remove = _addedWork.Any(x => !_workHandles.Contains(x));
        if (add != null || remove)
        {
            _addedWork.RemoveWhere(x => !_workHandles.Contains(x));
            var list = _world.Windows.Where(w => !(remove && IsStaleWork(w))).ToList();
            if (add != null)
            {
                list.AddRange(add);
                foreach (var w in add) _addedWork.Add(w.Handle);
                _scanner.Poke(); // 取樣哪些邊被擋住
            }
            _world.SetWindows(list);
            // 寵物不在這個視窗上：拿掉 World 裡的平台之後，World 的版本號會變，寵物自己會處理
        }

        if (!_scannerWork.SequenceEqual(_workHandles))
        {
            _scannerWork = _workHandles.ToArray();
            _scanner.WorkWindows = _scannerWork.Select(x => (IntPtr)x).ToArray();
        }
    }

    /// <summary>以前加進來的工作視窗、現在沒有寵物在上面工作了（資料夾視窗不算）。</summary>
    private bool IsStaleWork(WindowSurface w)
        => !_workHandles.Contains(w.Handle) && w.FolderPath == null && Native.ClassNameOf((IntPtr)w.Handle) != "CabinetWClass";

    private static WindowSurface? NewWorkSurface(IntPtr hwnd)
    {
        if (!IsShowing(hwnd) || !Native.TryGetVisibleRect(hwnd, out var r) || r.Width < 80 || r.Height < 60) return null;
        return new WindowSurface(hwnd.ToInt64(), new RectD(r.Left, r.Top, r.Right, r.Bottom)) { Title = Native.TitleOf(hwnd) };
    }

    /// <summary>這隻寵物現在應該站在哪個視窗上（0 = 沒有）。</summary>
    private long WorkWindowOf(PetHost h, double now)
    {
        if (h.Pet.IsResident || h.Away) return 0;
        var job = _jobs.JobOf(h.WorkerKey);
        // 安靜的工作只顯示對話框，寵物不動
        if (job is not { AtWork: true } || job is { Quiet: true, Pending: true }) return 0;
        IntPtr hwnd = IntPtr.Zero;
        if (job.Window != 0)
        {
            var w = new IntPtr(job.Window);
            if (Native.IsWindow(w))
            {
                var root = Native.GetAncestor(w, Native.GA_ROOT);
                hwnd = root != IntPtr.Zero ? root : w;
            }
        }
        else if (job.Place is { } place) hwnd = BrowserWindowOf(job.Key, place, now);
        if (hwnd == IntPtr.Zero || !IsShowing(hwnd)) return 0;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return 0;
        return hwnd.ToInt64();
    }

    /// <summary>瀏覽器工作所在的視窗：同樣的位置提示只找一次（沒找到的話過幾秒再試）。</summary>
    private IntPtr BrowserWindowOf(string key, WindowHint hint, double now)
    {
        if (_places.TryGetValue(key, out var c) && c.Hint == hint)
        {
            if (c.Hwnd != 0 && Native.IsWindow((IntPtr)c.Hwnd)) return (IntPtr)c.Hwnd;
            if (c.Hwnd == 0 && now - c.At < 5) return IntPtr.Zero;
        }
        var found = FindBrowserWindow(hint);
        if (_places.Count > 64) _places.Clear();
        _places[key] = (hint, found.ToInt64(), now);
        if (found != IntPtr.Zero) Log.Info($"瀏覽器的工作 {key} 在「{Native.TitleOf(found)}」");
        return found;
    }

    private static readonly string[] Browsers = { "chrome", "msedge", "brave", "vivaldi", "opera", "chromium", "arc", "thorium", "whale", "yandex" };

    /// <summary>
    /// 找出大小（換算 DPI 後）和提示一樣的 Chromium 瀏覽器視窗；分頁標題對得上的優先，位置接近的其次。
    /// 瀏覽器回報的座標是 DPI 縮放前的像素，多螢幕、不同縮放時位置不一定準，所以位置只用來分辨一樣大的視窗。
    /// </summary>
    private static IntPtr FindBrowserWindow(WindowHint hint)
    {
        IntPtr best = IntPtr.Zero;
        double bestScore = double.MaxValue;
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.ClassNameOf(hwnd) != "Chrome_WidgetWin_1" || !IsShowing(hwnd) || !Native.GetWindowRect(hwnd, out var r)) return true;
            double s = Math.Max(0.5, Native.DpiOf(hwnd) / 96.0);
            double dw = Math.Abs(r.Width / s - hint.Width), dh = Math.Abs(r.Height / s - hint.Height);
            if (dw > 24 || dh > 24) return true;
            if (!IsBrowser(hwnd)) return true;
            double score = dw + dh + 0.1 * (Math.Abs(r.Left / s - hint.Left) + Math.Abs(r.Top / s - hint.Top));
            if (hint.Title != null && Native.TitleOf(hwnd).Contains(hint.Title, StringComparison.Ordinal)) score -= 10000;
            if (score < bestScore)
            {
                bestScore = score;
                best = hwnd;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static bool IsBrowser(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var name = p.ProcessName.ToLowerInvariant();
            return Browsers.Any(b => name.Contains(b, StringComparison.Ordinal));
        }
        catch { return false; }
    }

    public void SetStandOnWorkWindows(bool on)
    {
        _settings.Jobs.StandOnWindows = on;
        _settings.Save();
    }

    private IEnumerable<string> WorkWindowDebugLines()
    {
        foreach (var h in _pets)
        {
            if (h.WorkHandle == 0) continue;
            var w = _world.FindWindow(h.WorkHandle);
            string where = w == null ? "（視窗太小或看不到）" : $"「{w.Title}」";
            var place = h.Pet.WorkPlace;
            string state = place == null ? "（看不到）" : h.Pet.AtStation() ? ""
                : HomeBehavior.HasSpot(h.Pet, place) ? "（還沒到）" : "（頂邊被擋住，沒地方站）";
            yield return $"  {h.Pet.Def.Name} 在 {where} 工作{state}";
        }
    }
}

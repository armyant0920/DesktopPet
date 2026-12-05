using System.Diagnostics;
using System.Runtime.InteropServices;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>行程的上下關係（誰啟動了誰）：找終端機視窗、停止指令時用。</summary>
internal static class ProcessTree
{
    /// <summary>所有行程：pid → (上層 pid, 執行檔名稱)。</summary>
    public static Dictionary<int, (int Parent, string Exe)> Parents()
    {
        var map = new Dictionary<int, (int, string)>();
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return map;
            do map[(int)e.th32ProcessID] = ((int)e.th32ParentProcessID, e.szExeFile ?? "");
            while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    /// <summary>某個行程底下的所有行程（子、孫…），越深的越前面。</summary>
    public static List<int> Descendants(int root) => Descendants(root, Parents());

    private static List<int> Descendants(int root, Dictionary<int, (int Parent, string Exe)> map)
    {
        var children = map.GroupBy(kv => kv.Value.Parent).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList());
        var result = new List<int>();
        var seen = new HashSet<int> { root };
        void Walk(int pid, int depth)
        {
            if (depth > 32 || !children.TryGetValue(pid, out var list)) return;
            foreach (var c in list)
            {
                if (!seen.Add(c)) continue;
                Walk(c, depth + 1);
                result.Add(c); // 子孫先加：先結束最底下的
            }
        }
        Walk(root, 0);
        return result;
    }

    /// <summary>
    /// 停止寵物跑的指令：結束 cmd 和它底下的主控台程式，但**留下有視窗的程式**（例如從指令開的 Excel）
    /// 和它們底下的行程，不會把你還沒存檔的東西關掉。回傳說明（沒有留下任何程式 = null）。
    /// </summary>
    public static string? StopSparingWindows(Process root)
    {
        var map = Parents();
        var tree = Descendants(root.Id, map);
        DateTime? rootStart = null;
        try { rootStart = root.StartTime; } catch { }

        var spared = new Dictionary<int, string>();
        var kill = new List<Process>();
        foreach (var pid in tree)
        {
            try
            {
                var p = Process.GetProcessById(pid);
                // 比 cmd 還早開始的不是它的子行程（pid 被重複使用）
                bool older = false;
                try { older = rootStart is { } rs && p.StartTime < rs; } catch { }
                if (older) { p.Dispose(); continue; }
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    spared[pid] = p.ProcessName;
                    p.Dispose();
                }
                else kill.Add(p);
            }
            catch { /* 已經結束 */ }
        }

        bool UnderSpared(int pid)
        {
            for (int i = 0; i < 32 && map.TryGetValue(pid, out var up) && up.Parent != root.Id; i++)
            {
                if (spared.ContainsKey(up.Parent)) return true;
                pid = up.Parent;
            }
            return false;
        }

        foreach (var p in kill)
        {
            try { if (!UnderSpared(p.Id)) p.Kill(); }
            catch { /* 已經結束、沒有權限 */ }
            finally { p.Dispose(); }
        }
        try { root.Kill(); } catch { }
        return spared.Count == 0 ? null : "有視窗的程式沒有關：" + string.Join("、", spared.Values.Distinct());
    }
}

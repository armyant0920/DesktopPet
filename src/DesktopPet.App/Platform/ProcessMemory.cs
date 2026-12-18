using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using DesktopPet.Core.Features.Memory;

namespace DesktopPet.App.Platform;

/// <summary>
/// 從 Windows 讀記憶體：總量（<see cref="Status"/>，很便宜，每幾秒讀一次）與每個行程（<see cref="Snapshot"/>，要幾十毫秒，在背景執行緒）。
/// 強制結束也在這裡（你要殺的多半是正常關不掉的程式）；能不能結束由 Core 的 <see cref="EndPolicy"/> 決定，
/// 結束之前比對開始時間，pid 被別的行程重複使用的不動。
/// </summary>
internal static class ProcessMemory
{
    // ───────── 總量 ─────────

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    /// <summary>記憶體總量與可用量；讀不到 = null。</summary>
    public static MemoryStatus? Status()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m) || m.ullTotalPhys == 0) return null;
        // 認可（commit）超過實體記憶體的部分大約就是分頁檔用掉的
        long commit = (long)(m.ullTotalPageFile - m.ullAvailPageFile);
        long used = (long)(m.ullTotalPhys - m.ullAvailPhys);
        return new MemoryStatus((long)m.ullTotalPhys, (long)m.ullAvailPhys, Math.Max(0, commit - used));
    }

    // ───────── 每個行程 ─────────

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, PROCESS_TERMINATE = 0x0001, SYNCHRONIZE = 0x00100000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenUser = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage,
            PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref PROCESS_MEMORY_COUNTERS_EX2 counters, uint size);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessCritical(IntPtr process, out bool critical);

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(int pid, out int session);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    private static readonly Lazy<SecurityIdentifier?> Me = new(() =>
    {
        try { return WindowsIdentity.GetCurrent().User; } catch { return null; }
    });

    private static readonly int MySession = Process.GetCurrentProcess().SessionId;

    /// <summary>執行檔路徑 → 檔案描述（讀版本資訊要開檔，記起來）。</summary>
    private static readonly ConcurrentDictionary<string, string?> Descriptions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>所有行程這一刻的樣子（背景執行緒；大約幾十毫秒）。</summary>
    public static List<ProcessSample> Snapshot(bool details = false)
    {
        var windows = WindowsByProcess();
        var parents = details ? ProcessTree.Parents() : null;
        var ports = details ? PortTable.Listening() : null;
        var result = new List<ProcessSample>();
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch { return result; }
        foreach (var p in all)
        {
            try
            {
                var sample = Sample(p, windows, details);
                if (parents != null && parents.TryGetValue(sample.Pid, out var up)) sample = sample with { ParentPid = up.Parent };
                if (ports != null && ports.TryGetValue(sample.Pid, out var used)) sample = sample with { Ports = used };
                result.Add(sample);
            }
            catch { /* 剛好結束了 */ }
            finally { p.Dispose(); }
        }
        return result;
    }

    private static ProcessSample Sample(Process p, Dictionary<int, (int Count, string? Title)> windows, bool details)
    {
        int pid = p.Id;
        string name = p.ProcessName;
        long fallback = 0;
        try { fallback = p.WorkingSet64; } catch { }
        windows.TryGetValue(pid, out var w);
        var s = new ProcessSample { Pid = pid, Name = name, Bytes = fallback, Exact = false, Windows = w.Count, WindowTitle = w.Title };
        if (pid is 0 or 4) return s;

        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return s;
        try
        {
            long bytes = fallback;
            bool exact = false;
            var c = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
            if (GetProcessMemoryInfo(h, ref c, c.cb) && c.PrivateWorkingSetSize != UIntPtr.Zero)
            {
                bytes = (long)c.PrivateWorkingSetSize;
                exact = true;
            }
            string? path = null;
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(h, 0, sb, ref size)) path = sb.ToString(0, (int)size);
            long started = GetProcessTimes(h, out long created, out _, out _, out _) ? created : 0;
            bool critical = IsProcessCritical(h, out bool crit) && crit;
            bool mine = ProcessIdToSessionId(pid, out int session) && session == MySession && SameUser(h);
            return s with
            {
                CommandLine = details ? CommandLineOf(h, pid, started) : null,
                Bytes = bytes,
                Exact = exact,
                Path = path,
                Description = path != null ? Describe(path) : null,
                Started = started,
                Critical = critical,
                Mine = mine,
            };
        }
        finally { CloseHandle(h); }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);

    private const int ProcessCommandLineInformation = 60;

    /// <summary>(pid, 開始時間) → 命令列（行程活著時不會變，記起來）。</summary>
    private static readonly ConcurrentDictionary<(int, long), string?> CommandLines = new();

    private static string? CommandLineOf(IntPtr h, int pid, long started)
    {
        if (started != 0 && CommandLines.TryGetValue((pid, started), out var cached)) return cached;
        string? line = null;
        try
        {
            NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out int len);
            if (len > 0 && len < 1 << 20)
            {
                var buf = Marshal.AllocHGlobal(len);
                try
                {
                    if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, len, out _) == 0)
                    {
                        // UNICODE_STRING：Length（位元組）、MaximumLength、Buffer
                        int bytes = (ushort)Marshal.ReadInt16(buf);
                        var text = Marshal.ReadIntPtr(buf, IntPtr.Size);
                        if (bytes > 0 && text != IntPtr.Zero) line = Marshal.PtrToStringUni(text, bytes / 2);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        catch { line = null; }
        if (started != 0)
        {
            if (CommandLines.Count > 4000) CommandLines.Clear();
            CommandLines[(pid, started)] = line;
        }
        return line;
    }

    private static string? Describe(string path)
        => Descriptions.GetOrAdd(path, p =>
        {
            try
            {
                var d = FileVersionInfo.GetVersionInfo(p).FileDescription?.Trim();
                return string.IsNullOrEmpty(d) ? null : d;
            }
            catch { return null; }
        });

    /// <summary>行程的擁有者是不是目前的使用者（讀不到 = 不是）。</summary>
    private static bool SameUser(IntPtr process)
    {
        if (Me.Value is not { } me) return false;
        if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return false;
        try
        {
            GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int len);
            if (len <= 0 || len > 4096) return false;
            var buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetTokenInformation(token, TokenUser, buf, len, out _)) return false;
                var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buf)); // TOKEN_USER.User.Sid
                return sid == me;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return false; }
        finally { CloseHandle(token); }
    }

    /// <summary>每個行程看得到的視窗（沒有擁有者、看得到、有標題的最上層視窗）：個數與第一個標題。</summary>
    private static Dictionary<int, (int Count, string? Title)> WindowsByProcess()
    {
        var map = new Dictionary<int, (int, string?)>();
        foreach (var (hwnd, pid) in TopWindows())
        {
            map.TryGetValue(pid, out var cur);
            map[pid] = (cur.Item1 + 1, cur.Item2 ?? Title(hwnd));
        }
        return map;
    }

    private static List<(IntPtr Hwnd, int Pid)> TopWindows()
    {
        var list = new List<(IntPtr, int)>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd) || Native.GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
            if (string.IsNullOrEmpty(Title(hwnd))) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            list.Add((hwnd, (int)pid));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private const uint GW_OWNER = 4;

    private static string? Title(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        int n = Native.GetWindowText(hwnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString(0, n) : null;
    }

    // ───────── 結束 ─────────

    /// <summary>還是同一個行程（pid 沒有被重複使用）並且還在跑。</summary>
    public static bool StillRunning(ProcessSample p)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, p.Pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            if (!GetProcessTimes(h, out long created, out long exit, out _, out _)) return false;
            if (p.Started != 0 && created != p.Started) return false;
            return Native.WaitForSingleObject(h, 0) != 0; // 0 = 已經結束
        }
        finally { CloseHandle(h); }
    }

    /// <summary>強制結束（只結束還是同一個行程的）。回傳結束了幾個。</summary>
    public static int Kill(IEnumerable<ProcessSample> processes)
    {
        int n = 0;
        foreach (var p in processes)
        {
            if (!StillRunning(p)) continue;
            var h = OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            if (h == IntPtr.Zero) continue;
            try
            {
                if (p.Started != 0 && (!GetProcessTimes(h, out long created, out _, out _, out _) || created != p.Started)) continue;
                if (TerminateProcess(h, 1)) n++;
            }
            finally { CloseHandle(h); }
        }
        return n;
    }
}

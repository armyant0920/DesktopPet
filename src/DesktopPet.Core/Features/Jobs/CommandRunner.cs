using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>指令跑完的結果。</summary>
public sealed record CommandResult
{
    public int ExitCode { get; init; }
    public bool TimedOut { get; init; }
    public bool Cancelled { get; init; }
    /// <summary>沒辦法開始執行（找不到程式、資料夾不存在…）。</summary>
    public string? StartError { get; init; }
    /// <summary>最後幾行輸出（標準輸出和錯誤輸出混在一起，依出現順序）。</summary>
    public string Tail { get; init; } = "";
    /// <summary>最後一行有字的輸出。</summary>
    public string LastLine { get; init; } = "";
    /// <summary>錯誤輸出的最後一行有字的內容（失敗時通常就是原因）。</summary>
    public string LastErrorLine { get; init; } = "";
    /// <summary>標準輸出的雜湊（「結果變了才叫我」用）。</summary>
    public string OutputHash { get; init; } = "";
    public TimeSpan Duration { get; init; }

    public bool Succeeded => StartError == null && !TimedOut && !Cancelled && ExitCode == 0;
}

/// <summary>
/// 執行使用者設定的指令（Windows：cmd.exe /c；其他：/bin/sh -c），不開視窗、收集輸出。
/// 只執行使用者自己輸入、確認過的指令；有風險的指令要先經過 <see cref="CommandSafety"/> 的確認（由 App 負責問）。
/// </summary>
public static class CommandRunner
{
    public const int TailLines = 60;

    public static ProcessStartInfo StartInfo(string command, string? workDir, Encoding? encoding)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = encoding ?? Encoding.UTF8,
            StandardErrorEncoding = encoding ?? Encoding.UTF8,
        };
        if (OperatingSystem.IsWindows())
        {
            // cmd 的引號規則：/s /c "整段指令" 會拿掉最外層的引號，裡面原封不動
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") is { Length: > 0 } cs ? cs : "cmd.exe";
            // 先把主控台字碼頁切成 UTF-8（chcp 65001），中文輸出才不會變亂碼；Python 也改用 UTF-8 輸出
            psi.Arguments = "/d /s /c \"chcp 65001>nul & " + command + "\"";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
        }
        else
        {
            psi.FileName = "/bin/sh";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
        }
        if (!string.IsNullOrWhiteSpace(workDir)) psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(workDir);
        return psi;
    }

    /// <summary>執行並等它結束。<paramref name="onLine"/> 每收到一行輸出就呼叫一次（背景執行緒）。</summary>
    public static async Task<CommandResult> RunAsync(string command, string? workDir, TimeSpan? timeout = null, Encoding? encoding = null,
        Action<string>? onLine = null, CancellationToken cancel = default)
    {
        var sw = Stopwatch.StartNew();
        var tail = new Queue<string>();
        var gate = new object();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string lastLine = "", lastError = "";

        void Add(string? line, bool stdout)
        {
            if (line == null) return;
            lock (gate)
            {
                tail.Enqueue(line);
                while (tail.Count > TailLines) tail.Dequeue();
                if (line.Trim().Length > 0)
                {
                    lastLine = line.Trim();
                    if (!stdout) lastError = lastLine;
                }
                if (stdout) hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
            }
            try { onLine?.Invoke(line); } catch { }
        }

        var psi = StartInfo(command, workDir, encoding);
        if (psi.WorkingDirectory is { Length: > 0 } wd && !Directory.Exists(wd))
            return new CommandResult { StartError = $"找不到資料夾：{wd}", ExitCode = -1 };

        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => Add(e.Data, true);
        p.ErrorDataReceived += (_, e) => Add(e.Data, false);
        try
        {
            if (!p.Start()) return new CommandResult { StartError = "沒辦法開始執行", ExitCode = -1 };
        }
        catch (Exception ex)
        {
            return new CommandResult { StartError = ex.Message, ExitCode = -1 };
        }
        try { p.StandardInput.Close(); } catch { } // 等著輸入的指令會直接讀到結尾，不會卡住
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        bool timedOut = false, cancelled = false;
        using var timeoutCts = timeout is { } t && t > TimeSpan.Zero ? new CancellationTokenSource(t) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeoutCts.Token);
        try { await p.WaitForExitAsync(linked.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            cancelled = cancel.IsCancellationRequested;
            timedOut = !cancelled;
            try { p.Kill(entireProcessTree: true); } catch { }
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }
        // 讓還在路上的輸出收完
        try { p.WaitForExit(2000); } catch { }

        int code;
        try { code = p.HasExited ? p.ExitCode : -1; } catch { code = -1; }
        lock (gate)
        {
            return new CommandResult
            {
                ExitCode = code,
                TimedOut = timedOut,
                Cancelled = cancelled,
                Tail = string.Join("\n", tail),
                LastLine = lastLine,
                LastErrorLine = lastError,
                OutputHash = Convert.ToHexString(hash.GetCurrentHash()),
                Duration = sw.Elapsed,
            };
        }
    }

    /// <summary>結果的一句話說明。</summary>
    public static string Summary(CommandResult r)
    {
        if (r.StartError != null) return "沒辦法執行：" + r.StartError;
        if (r.Cancelled) return "已停止";
        if (r.TimedOut) return $"超過時間，已停止（{Format(r.Duration)}）";
        // 失敗時優先用錯誤輸出的最後一行（標準輸出和錯誤輸出是分開送來的，先後順序不一定）
        var last = r.ExitCode != 0 && r.LastErrorLine.Length > 0 ? r.LastErrorLine : r.LastLine;
        var line = last.Length > 40 ? last[..40] + "…" : last;
        return r.ExitCode == 0
            ? (line.Length > 0 ? line : $"完成（{Format(r.Duration)}）")
            : $"失敗（代碼 {r.ExitCode}）" + (line.Length > 0 ? "：" + line : "");
    }

    public static string Format(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}

/// <summary>
/// 找出可能有風險的指令（刪除、覆寫、格式化、關機、改系統設定、下載後直接執行…）。
/// 不是安全防護（有心的指令一定繞得過），而是提醒：這類指令每次執行前都要先問使用者。
/// </summary>
public static class CommandSafety
{
    private static readonly (Regex Pattern, string Reason)[] Rules =
    {
        (R(@"(^|[\s;&|(])(del|erase|rd|rmdir|rm|ri|unlink|shred)(\.exe)?(\s|$)|Remove-Item|Clear-RecycleBin"), "會刪除檔案或資料夾"),
        (R(@"robocopy\b.*\s/(mir|purge|move)\b"), "會刪除或搬走檔案（robocopy /MIR /PURGE /MOVE）"),
        (R(@"(^|[\s;&|(])(move|mv|ren|rename|Move-Item|Rename-Item)(\.exe)?\s"), "會搬動或改名檔案"),
        (R(@"(?<![>&\d])>(?!>|&)|Set-Content|Out-File|Clear-Content"), "會覆寫檔案的內容"),
        (R(@"(^|[\s;&|(])format(\.com)?\s+[a-z]:|Format-Volume|diskpart|mkfs|fdisk"), "會格式化磁碟"),
        (R(@"\b(shutdown|reboot|logoff|Restart-Computer|Stop-Computer)\b"), "會關機、重新開機或登出"),
        (R(@"\breg(\.exe)?\s+(delete|add|import|load)\b|Remove-ItemProperty|Set-ItemProperty|New-ItemProperty"), "會修改登錄檔"),
        (R(@"\b(bcdedit|icacls|takeown|cacls|netsh|schtasks|setx)\b|cipher(\.exe)?\s+/w|\bsc(\.exe)?\s+(delete|stop|config|create)\b"), "會修改系統設定或權限"),
        (R(@"\b(taskkill|Stop-Process|kill|pkill|killall)\b"), "會結束其他程式"),
        (R(@"\bgit\s+(push\b.*(--force|\s-f\b)|reset\s+--hard|clean\s+-\w*f|checkout\s+--\s|branch\s+-D|stash\s+(drop|clear))"), "會改寫或丟掉 git 的內容"),
        (R(@"(curl|wget|iwr|irm|Invoke-WebRequest|Invoke-RestMethod)\b.*\|\s*(sh|bash|iex|Invoke-Expression|powershell|pwsh|cmd)\b|\biex\b|Invoke-Expression"), "會下載程式碼並直接執行"),
        (R(@"\b(runas|sudo)\b|-Verb\s+RunAs"), "會用系統管理員權限執行"),
    };

    private static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>可能的風險（中文說明）；空的 = 看起來只是讀取或建置之類的一般指令。</summary>
    public static IReadOnlyList<string> Risks(string command)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(command)) return list;
        foreach (var (p, reason) in Rules)
            if (p.IsMatch(command) && !list.Contains(reason)) list.Add(reason);
        return list;
    }
}

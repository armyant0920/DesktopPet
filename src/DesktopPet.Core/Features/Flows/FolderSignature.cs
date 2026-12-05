using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Features.Flows;

/// <summary>
/// 資料夾的「樣子」：符合條件的檔案有幾個，以及每個檔案的名稱、大小、修改時間合起來的雜湊。
/// 只用來判斷「和上次比有沒有變」，不告訴腳本哪些檔案變了（那是腳本自己的事，例如 robocopy）。
/// </summary>
public static class FolderSignature
{
    public const int MaxFiles = 200_000;

    /// <summary>檔名符合 "*.pdf;*.xlsx" 這樣的條件（不分大小寫）；空的條件 = 全部符合。</summary>
    public static bool Matches(string fileName, string? patterns)
    {
        if (string.IsNullOrWhiteSpace(patterns)) return true;
        foreach (var p in Split(patterns))
            if (Glob(p).IsMatch(fileName)) return true;
        return false;
    }

    private static IEnumerable<string> Split(string patterns)
        => patterns.Split(new[] { ';', ',', '，', '、', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static readonly Dictionary<string, Regex> Cache = new();

    private static Regex Glob(string pattern)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(pattern, out var r)) return r;
            var rx = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            r = new Regex(rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (Cache.Count > 200) Cache.Clear();
            return Cache[pattern] = r;
        }
    }

    /// <summary>
    /// 算出資料夾現在的樣子：<c>檔案數:雜湊</c>。資料夾不存在、讀不到 = null。
    /// 隱藏、系統檔案不算；檔案太多時只看前 <see cref="MaxFiles"/> 個。
    /// </summary>
    public static string? Compute(string folder, string? pattern, string? ignore, bool subfolders)
    {
        try
        {
            folder = Environment.ExpandEnvironmentVariables(folder ?? "");
            if (folder.Length == 0 || !Directory.Exists(folder)) return null;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = subfolders,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                ReturnSpecialDirectories = false,
            };
            var entries = new List<string>();
            var dir = new DirectoryInfo(folder);
            foreach (var f in dir.EnumerateFiles("*", options))
            {
                if (!Matches(f.Name, pattern) || !string.IsNullOrWhiteSpace(ignore) && Matches(f.Name, ignore)) continue;
                string rel = Path.GetRelativePath(dir.FullName, f.FullName);
                long size;
                long ticks;
                try
                {
                    size = f.Length;
                    ticks = f.LastWriteTimeUtc.Ticks;
                }
                catch (IOException) { continue; } // 剛好被刪掉
                entries.Add(rel.ToUpperInvariant() + "|" + size.ToString(CultureInfo.InvariantCulture) + "|" + ticks.ToString(CultureInfo.InvariantCulture));
                if (entries.Count >= MaxFiles) break;
            }
            entries.Sort(StringComparer.Ordinal);
            ulong h = 14695981039346656037UL;
            foreach (var e in entries)
            {
                foreach (var b in Encoding.UTF8.GetBytes(e))
                {
                    h ^= b;
                    h *= 1099511628211UL;
                }
                h ^= 0xFF;
                h *= 1099511628211UL;
            }
            return entries.Count.ToString(CultureInfo.InvariantCulture) + ":" + h.ToString("x16", CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>沒有任何符合條件的檔案。</summary>
    public static bool IsEmpty(string? signature) => signature != null && signature.StartsWith("0:", StringComparison.Ordinal);

    /// <summary>檔案數（看不懂 = -1）。</summary>
    public static int Count(string? signature)
        => signature != null && signature.IndexOf(':') is var i and > 0 && int.TryParse(signature[..i], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
}

/// <summary>掃描完資料夾之後要做什麼。</summary>
public enum FolderDecision
{
    /// <summary>沒變化（或找不到資料夾）。</summary>
    None,
    /// <summary>第一次看到、而且是空的：記下來當基準就好。</summary>
    Baseline,
    /// <summary>有變化，但檔案可能還在複製：過一會兒再掃一次（<see cref="FolderChange.RecheckAt"/>）。</summary>
    Wait,
    /// <summary>開始流程。</summary>
    Run,
}

/// <summary>
/// 判斷資料夾的變化要不要開始流程（純邏輯，方便測試）。
/// 基準（<see cref="FlowState.Signature"/>）是流程上次跑完時的樣子；沒有基準 = 第一次：有檔案就開始一次（一次性的整批）。
/// 檔案系統的通知已經安靜了一段時間 = 確定了；定時掃描、開啟時的掃描看到的變化要隔一段時間再掃一次、一樣才算數。
/// </summary>
public sealed class FolderChange
{
    public string? Candidate { get; private set; }
    public DateTime CandidateAt { get; private set; }
    public DateTime RecheckAt { get; private set; }

    public FolderDecision Decide(FlowState state, string? signature, bool settled, DateTime now, int quietSeconds)
    {
        if (signature == null) return FolderDecision.None;
        if (state.Signature == null && FolderSignature.IsEmpty(signature))
        {
            state.Signature = signature;
            Candidate = null;
            return FolderDecision.Baseline;
        }
        if (signature == state.Signature)
        {
            Candidate = null;
            return FolderDecision.None;
        }
        if (!settled)
        {
            var quiet = TimeSpan.FromSeconds(Math.Max(5, quietSeconds));
            if (Candidate != signature)
            {
                Candidate = signature;
                CandidateAt = now;
            }
            if (now - CandidateAt < quiet)
            {
                RecheckAt = CandidateAt + quiet;
                return FolderDecision.Wait;
            }
        }
        Candidate = null;
        return FolderDecision.Run;
    }

    public void Clear() => Candidate = null;
}

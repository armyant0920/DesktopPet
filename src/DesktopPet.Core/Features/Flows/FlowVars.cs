using System.Globalization;
using System.Text.RegularExpressions;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Features.Flows;

/// <summary>
/// 步驟拿得到的參數：寵物本來就知道的事實，不是業務邏輯。指令裡寫 <c>{名稱}</c>，
/// 環境變數是 <c>PET_名稱</c>（大寫，例如 <c>%PET_FOLDER%</c>）。
/// <list type="table">
/// <item><term>{flow}</term><description>流程的名稱</description></item>
/// <item><term>{folder}</term><description>盯著的資料夾（交給寵物的檔案：第一個檔案所在的資料夾；其他是空的）</description></item>
/// <item><term>{reason}</term><description>為什麼開始：manual、schedule、folder、after、startup、files</description></item>
/// <item><term>{run}</term><description>這是第幾次成功執行（之前成功的次數 + 1；1 = 第一次）</description></item>
/// <item><term>{last_ok}</term><description>上次成功的時間（yyyy-MM-dd HH:mm:ss；沒有 = 空的）</description></item>
/// <item><term>{time}</term><description>這次開始的時間</description></item>
/// <item><term>{date}</term><description>這次開始的日期（yyyy-MM-dd）</description></item>
/// <item><term>{status}</term><description>到目前為止：ok 或 failed（給「失敗了也執行」的步驟）</description></item>
/// <item><term>{failed_step}</term><description>失敗的步驟名稱</description></item>
/// <item><term>{after}、{after_status}</term><description>接在哪個流程後面、那個流程的結果</description></item>
/// <item><term>{file}</term><description>交給寵物的檔案（每個檔案各跑一次時 = 這一個；整批時 = 第一個）</description></item>
/// <item><term>{files}</term><description>這次的所有檔案，每個都加了引號、用空白隔開</description></item>
/// <item><term>{files_list}</term><description>一個文字檔的路徑：所有交給寵物的檔案，一行一個（UTF-8）</description></item>
/// <item><term>{count}</term><description>{files} 有幾個檔案</description></item>
/// </list>
/// 前面的步驟印出 <c>::pet set 名稱=值</c>，後面的步驟就可以用 <c>{名稱}</c>。
/// </summary>
public static class FlowVars
{
    public static readonly string[] BuiltIn = { "flow", "folder", "reason", "run", "last_ok", "time", "date", "status", "failed_step", "after", "after_status", "file", "files", "files_list", "count" };

    public const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

    private static readonly Regex Placeholder = new(@"\{([A-Za-z_][A-Za-z0-9_]{0,39})\}", RegexOptions.CultureInvariant);

    public static bool IsBuiltIn(string name) => BuiltIn.Contains(name, StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string> New() => new(StringComparer.OrdinalIgnoreCase);

    /// <summary>一次執行開始時的參數。</summary>
    /// <param name="files">交給寵物的檔案（拖檔案給寵物）；<paramref name="filesList"/> 是寫好的清單檔。</param>
    public static Dictionary<string, string> Start(FlowDefinition f, FlowState s, string reason, DateTime now, IReadOnlyDictionary<string, string>? extra = null,
        IReadOnlyList<string>? files = null, string? filesList = null, string? home = null)
    {
        var v = New();
        // 接在別的流程後面：那個流程 ::pet set 的值也帶過來（內建的名稱不會被蓋掉）
        if (extra != null)
            foreach (var (k, val) in extra)
                if (PetMarkers.IsName(k)) v[k] = val;
        v["flow"] = f.Name;
        files ??= Array.Empty<string>();
        // 盯資料夾的流程 = 盯著的資料夾；住在資料夾裡的寵物做的 = 牠的資料夾；交給寵物的檔案 = 第一個檔案所在的資料夾
        v["folder"] = f.Trigger.Kind == FlowTriggerKind.Folder ? System.Environment.ExpandEnvironmentVariables(f.Trigger.Folder ?? "")
            : !string.IsNullOrEmpty(home) ? home
            : files.Count > 0 ? Path.GetDirectoryName(files[0]) ?? "" : "";
        v["reason"] = reason;
        v["run"] = (s.Runs + 1).ToString(CultureInfo.InvariantCulture);
        v["last_ok"] = s.LastOk?.ToString(TimeFormat, CultureInfo.InvariantCulture) ?? "";
        v["time"] = now.ToString(TimeFormat, CultureInfo.InvariantCulture);
        v["date"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        v["status"] = "ok";
        v["failed_step"] = "";
        v["file"] = files.Count > 0 ? files[0] : "";
        v["files"] = string.Join(" ", files.Select(x => "\"" + x + "\""));
        v["files_list"] = filesList ?? "";
        v["count"] = files.Count.ToString(CultureInfo.InvariantCulture);
        if (!v.ContainsKey("after")) v["after"] = "";
        if (!v.ContainsKey("after_status")) v["after_status"] = "";
        return v;
    }

    /// <summary>
    /// 把 <c>{名稱}</c> 換成值。不認得的名稱原封不動（例如 PowerShell 的 <c>{ $_.Name }</c>）。
    /// 值是原樣放進去的：路徑可能有空白，指令裡請自己加引號，例如 <c>"{folder}"</c>；
    /// 值裡可能有 &amp;、| 之類的符號時，改用環境變數（<c>%PET_FOLDER%</c>）比較保險。
    /// </summary>
    public static string Expand(string text, IReadOnlyDictionary<string, string> vars)
        => string.IsNullOrEmpty(text) ? text ?? ""
            : Placeholder.Replace(text, m => vars.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

    /// <summary>指令裡用到、但目前沒有的名稱（設定時提醒打錯字；::pet set 的名稱執行時才知道，所以只是提醒）。</summary>
    public static List<string> Unknown(string text, IEnumerable<string> known)
    {
        var set = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (Match m in Placeholder.Matches(text ?? ""))
        {
            var name = m.Groups[1].Value;
            if (!set.Contains(name) && !list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
        }
        return list;
    }

    /// <summary>環境變數：PET_名稱（大寫）。</summary>
    public static Dictionary<string, string?> Environment(IReadOnlyDictionary<string, string> vars)
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in vars) env["PET_" + k.ToUpperInvariant()] = v;
        return env;
    }

    /// <summary>為什麼開始（中文）。</summary>
    public static string ReasonName(string reason) => reason switch
    {
        "manual" => "手動",
        "schedule" => "定時",
        "folder" => "資料夾有變化",
        "after" => "接在別的流程後面",
        "startup" => "DesktopPet 開啟時",
        "files" => "交給寵物的檔案",
        _ => reason,
    };
}

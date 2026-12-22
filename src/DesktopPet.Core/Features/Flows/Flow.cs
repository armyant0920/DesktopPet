using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopPet.Core.Features.Flows;

/// <summary>
/// 流程：<b>什麼時候開始</b>（觸發）→ <b>照順序呼叫哪些程式</b>（步驟）→ 把結果告訴你。
/// 寵物只負責觸發與串接；要搬哪些檔案、寄信給誰、寫進哪張表，都由步驟裡你自己的程式決定。
/// 步驟拿得到的參數見 <see cref="FlowVars"/>。
/// </summary>
public sealed class FlowDefinition
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "";
    /// <summary>停用的流程不會自己開始（還是可以手動執行）。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>交給哪一種寵物（品種 id）；null = 有空的寵物。</summary>
    public string? Pet { get; set; }
    public FlowTrigger Trigger { get; set; } = new();
    /// <summary>第一次成功之後就不再自己開始（一次性的任務）；「重設」之後可以再來一次。</summary>
    public bool Once { get; set; }
    /// <summary>什麼時候叫你：always 每次跑完、failed 只有失敗時、changed 結果和上次不一樣時（壞掉叫一次、恢復再說一次）。</summary>
    public string Notify { get; set; } = "always";
    /// <summary>
    /// 背景執行：跑的時候寵物照常活動（不擺出在忙的樣子），只有要叫你的時候才出現。
    /// 適合每分鐘檢查一次 server、API 這種很快、很常跑的流程。
    /// </summary>
    public bool Background { get; set; }
    public List<FlowStep> Steps { get; set; } = new();

    public static string NewId() => Guid.NewGuid().ToString("N")[..10];

    public FlowDefinition Clone() => JsonSerializer.Deserialize<FlowDefinition>(JsonSerializer.Serialize(this, FlowStore.Json), FlowStore.Json)!;
}

public enum FlowTriggerKind
{
    /// <summary>只有你叫牠的時候。</summary>
    Manual,
    /// <summary>每 N 分鐘，或每天（每週幾）幾點。</summary>
    Schedule,
    /// <summary>資料夾裡的檔案有變化（新增、修改、刪除），安靜一段時間之後。</summary>
    Folder,
    /// <summary>另一個流程結束之後。</summary>
    AfterFlow,
    /// <summary>DesktopPet 開啟時（給一直跑著的腳本）。</summary>
    Startup,
    /// <summary>把檔案拖給寵物（或從搜尋結果交給寵物）：步驟用 {file}、{files}、{files_list} 拿到這些檔案。</summary>
    Files,
}

/// <summary>流程什麼時候開始。不管哪一種，都可以隨時手動執行。</summary>
public sealed class FlowTrigger
{
    public const string DefaultIgnore = "~$*;*.tmp;*.crdownload;*.part;Thumbs.db;desktop.ini";

    public FlowTriggerKind Kind { get; set; } = FlowTriggerKind.Manual;

    // ───── 定時 ─────
    /// <summary>每幾分鐘一次（大於 0 時用這個，不看 <see cref="At"/>）。</summary>
    public int EveryMinutes { get; set; }
    /// <summary>每天的這些時間（"09:00"）。</summary>
    public List<string> At { get; set; } = new();
    /// <summary>星期幾（0 = 星期日 … 6 = 星期六）；空的 = 每天。</summary>
    public List<int> Days { get; set; } = new();
    /// <summary>錯過的時間（電腦關著、DesktopPet 沒開）開啟後補跑一次。</summary>
    public bool CatchUp { get; set; }

    // ───── 資料夾 ─────
    public string? Folder { get; set; }
    /// <summary>只看這些檔案（"*.pdf;*.xlsx"）；空的 = 全部。</summary>
    public string? Pattern { get; set; }
    /// <summary>不看這些檔案（Office 的暫存檔、下載到一半的檔案…）。</summary>
    public string? Ignore { get; set; } = DefaultIgnore;
    public bool Subfolders { get; set; } = true;
    /// <summary>最後一次變化之後安靜幾秒才開始（等檔案複製完）。</summary>
    public int QuietSeconds { get; set; } = 30;
    /// <summary>每幾分鐘重新掃一次（網路磁碟的變化通知不一定可靠）。</summary>
    public int RescanMinutes { get; set; } = 5;

    // ───── 拖檔案給寵物 ─────
    /// <summary>每個檔案各跑一次（{file} = 這個檔案）；false = 整批跑一次。<see cref="Pattern"/> 是能交給這個流程的檔案。</summary>
    public bool EachFile { get; set; }

    // ───── 另一個流程之後 ─────
    public string? AfterFlow { get; set; }
    /// <summary>ok 成功之後、failed 失敗之後、any 不管成功失敗。</summary>
    public string When { get; set; } = "ok";
}

/// <summary>流程的一個步驟：一個指令（程式、腳本…），或一個 HTTP 請求（<see cref="Http"/>）。</summary>
public sealed class FlowStep
{
    public string Name { get; set; } = "";
    /// <summary>要執行的指令，可以用 {folder}、{run} 這樣的參數（<see cref="FlowVars"/>）。</summary>
    public string Command { get; set; } = "";
    /// <summary>不是 null = 這一步是呼叫 API（不用 <see cref="Command"/>、<see cref="Folder"/>）。</summary>
    public HttpStep? Http { get; set; }
    /// <summary>在哪個資料夾執行（空的 = 盯著的資料夾，沒有的話是使用者資料夾）。</summary>
    public string? Folder { get; set; }
    /// <summary>最多跑幾分鐘（0 = 不限）。</summary>
    public int TimeoutMinutes { get; set; } = 30;
    /// <summary>前面的步驟失敗了也執行（例如把結果寫回去、通知失敗）。</summary>
    public bool Always { get; set; }

    public string DisplayName(int index) => string.IsNullOrWhiteSpace(Name) ? $"步驟 {index + 1}" : Name.Trim();

    /// <summary>給人看的一行：指令，或「POST 網址」。</summary>
    public string Describe() => Http is { } h ? $"{h.Method} {h.Url}" : Command;
}

/// <summary>流程執行的紀錄（存在本機，不跟著流程匯出）。</summary>
public sealed class FlowState
{
    /// <summary>成功執行了幾次（{run} = 這個數字 + 1）。</summary>
    public int Runs { get; set; }
    public DateTime? LastOk { get; set; }
    public DateTime? LastRun { get; set; }
    /// <summary>上次的結果：ok、failed、skipped、cancelled。</summary>
    public string? LastResult { get; set; }
    /// <summary>上次成功或失敗（略過、停止的不算）：「結果和上次不一樣時叫我」用。</summary>
    public string? LastVerdict { get; set; }
    public string? LastSummary { get; set; }
    /// <summary>一次性的流程已經成功過了。</summary>
    public bool Finished { get; set; }
    /// <summary>上次執行完時資料夾的樣子（<see cref="FolderSignature"/>）。</summary>
    public string? Signature { get; set; }
    /// <summary>建立（或第一次看到）這個流程的時間：在這之前的定時不算錯過。</summary>
    public DateTime Created { get; set; } = DateTime.Now;

    /// <summary>重設：下一次當作第一次。</summary>
    public void Reset()
    {
        Runs = 0;
        LastOk = null;
        Finished = false;
        Signature = null;
        LastResult = null;
        LastVerdict = null;
        LastSummary = null;
    }
}

/// <summary>流程檔（flows.json，也是匯出的格式）。</summary>
public sealed class FlowFile
{
    public int Version { get; set; } = 1;
    public List<FlowDefinition> Flows { get; set; } = new();
}

/// <summary>讀寫流程與執行紀錄。</summary>
public static class FlowStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>讀流程檔；檔案不存在 = 空的。格式錯誤會丟出例外（呼叫的人要先備份，不要蓋掉）。</summary>
    public static List<FlowDefinition> LoadFlows(string path)
    {
        if (!File.Exists(path)) return new();
        return Parse(File.ReadAllText(path));
    }

    public static List<FlowDefinition> Parse(string json)
    {
        var file = JsonSerializer.Deserialize<FlowFile>(json, Json) ?? new FlowFile();
        foreach (var f in file.Flows) Normalize(f);
        return file.Flows;
    }

    public static string Serialize(IEnumerable<FlowDefinition> flows)
        => JsonSerializer.Serialize(new FlowFile { Flows = flows.ToList() }, Json);

    public static void SaveFlows(string path, IEnumerable<FlowDefinition> flows) => WriteAtomic(path, Serialize(flows));

    public static Dictionary<string, FlowState> LoadState(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, FlowState>>(File.ReadAllText(path), Json) ?? new();
        }
        catch (JsonException) { }
        return new();
    }

    public static void SaveState(string path, IReadOnlyDictionary<string, FlowState> state)
        => WriteAtomic(path, JsonSerializer.Serialize(state, Json));

    /// <summary>
    /// 匯入：和已經有的流程 id 重複的換一個新的 id（同一批裡「另一個流程之後」的參照也跟著換）。
    /// </summary>
    public static List<FlowDefinition> Import(string json, IEnumerable<string> existingIds)
    {
        var flows = Parse(json);
        var taken = new HashSet<string>(existingIds);
        var map = new Dictionary<string, string>();
        foreach (var f in flows)
        {
            if (string.IsNullOrWhiteSpace(f.Id) || taken.Contains(f.Id))
            {
                var id = FlowDefinition.NewId();
                if (!string.IsNullOrWhiteSpace(f.Id)) map[f.Id] = id;
                f.Id = id;
            }
            taken.Add(f.Id);
        }
        foreach (var f in flows)
            if (f.Trigger.AfterFlow is { } a && map.TryGetValue(a, out var id)) f.Trigger.AfterFlow = id;
        return flows;
    }

    /// <summary>
    /// 舊版「幫我跑指令」（存在某隻寵物身上的一個指令）換成一步的流程，交給同一種寵物。
    /// 開啟時自動開始 → DesktopPet 開啟時；每 N 分鐘 → 定時；其他 → 手動。
    /// 「輸出和上次不一樣時叫我」沒有對應的設定（比對輸出是腳本的事），改成每次都叫。
    /// </summary>
    public static FlowDefinition FromLegacyCommand(string command, string? folder, int repeatMinutes, int timeoutMinutes, bool autoStart, string? notify, string? pet)
    {
        var t = command.Trim().Replace("\r", " ").Replace("\n", " ");
        var f = new FlowDefinition
        {
            Name = t.Length > 32 ? t[..32] + "…" : t,
            Pet = pet,
            Notify = notify == "failed" ? "failed" : "always",
            Trigger = autoStart ? new FlowTrigger { Kind = FlowTriggerKind.Startup }
                : repeatMinutes > 0 ? new FlowTrigger { Kind = FlowTriggerKind.Schedule, EveryMinutes = repeatMinutes }
                : new FlowTrigger(),
            Steps = { new FlowStep { Command = command.Trim(), Folder = folder, TimeoutMinutes = Math.Max(0, timeoutMinutes) } },
        };
        Normalize(f);
        return f;
    }

    /// <summary>設定有問題的地方（給設定對話框與匯入時顯示）；空的 = 沒問題。</summary>
    public static List<string> Problems(FlowDefinition f, IEnumerable<FlowDefinition>? all = null)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(f.Name)) list.Add("請幫流程取個名字");
        if (f.Steps.Count == 0) list.Add("至少要有一個步驟");
        for (int i = 0; i < f.Steps.Count; i++)
        {
            var s = f.Steps[i];
            if (s.Http is { } h) list.AddRange(HttpTemplate.Check(h).Select(p => $"{s.DisplayName(i)}：{p}"));
            else if (string.IsNullOrWhiteSpace(s.Command)) list.Add($"{s.DisplayName(i)}沒有指令");
        }
        var t = f.Trigger;
        switch (t.Kind)
        {
            case FlowTriggerKind.Schedule:
                if (t.EveryMinutes <= 0 && FlowSchedule.Times(t).Count == 0) list.Add("定時：請設定每幾分鐘，或每天幾點（例如 09:00）");
                if (t.EveryMinutes <= 0 && t.At.Any(a => FlowSchedule.ParseTime(a) == null)) list.Add("定時：時間要寫成 09:00 這樣");
                break;
            case FlowTriggerKind.Folder:
                if (string.IsNullOrWhiteSpace(t.Folder)) list.Add("請選擇要盯著的資料夾");
                break;
            case FlowTriggerKind.AfterFlow:
                if (string.IsNullOrWhiteSpace(t.AfterFlow)) list.Add("請選擇接在哪個流程後面");
                else if (t.AfterFlow == f.Id) list.Add("不能接在自己後面");
                else if (all != null && all.All(x => x.Id != t.AfterFlow)) list.Add("接在後面的那個流程不見了");
                else if (all != null && MakesLoop(f, all)) list.Add("這樣接會繞成一圈（流程會一直互相觸發）");
                break;
        }
        return list;
    }

    /// <summary>「另一個流程之後」繞成一圈。</summary>
    public static bool MakesLoop(FlowDefinition f, IEnumerable<FlowDefinition> all)
    {
        var byId = all.Where(x => x.Id != f.Id).Append(f).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Last());
        var seen = new HashSet<string>();
        var cur = f;
        while (cur.Trigger.Kind == FlowTriggerKind.AfterFlow && cur.Trigger.AfterFlow is { } prev)
        {
            if (prev == f.Id) return true;
            if (!seen.Add(prev) || !byId.TryGetValue(prev, out var next)) return false;
            cur = next;
        }
        return false;
    }

    private static void Normalize(FlowDefinition f)
    {
        f.Name ??= "";
        f.Trigger ??= new FlowTrigger();
        f.Steps ??= new();
        f.Steps.RemoveAll(s => s == null);
        f.Trigger.At ??= new();
        f.Trigger.Days ??= new();
        f.Notify = f.Notify is "failed" or "changed" ? f.Notify : "always";
        f.Trigger.When = f.Trigger.When is "failed" or "any" ? f.Trigger.When : "ok";
        f.Trigger.QuietSeconds = Math.Clamp(f.Trigger.QuietSeconds, 0, 3600);
        f.Trigger.RescanMinutes = Math.Clamp(f.Trigger.RescanMinutes, 0, 1440);
        f.Trigger.EveryMinutes = Math.Clamp(f.Trigger.EveryMinutes, 0, 7 * 1440);
        foreach (var s in f.Steps)
        {
            s.Command ??= "";
            s.Name ??= "";
            s.TimeoutMinutes = Math.Clamp(s.TimeoutMinutes, 0, 24 * 60);
            s.Http?.Normalize();
        }
    }

    internal static void WriteAtomic(string path, string text)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }
}

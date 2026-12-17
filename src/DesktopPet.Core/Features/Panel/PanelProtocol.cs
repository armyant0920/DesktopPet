using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Features.Panel;

/// <summary>控制面板（HTML）送來的一個要求：做什麼（<see cref="Name"/>）、對哪一份工作（<see cref="Key"/>）、參數（<see cref="Arg"/>）。</summary>
public sealed record PanelCommand(string Name, string? Key = null, string? Arg = null);

/// <summary>
/// 系統匣控制面板和 App 之間的訊息。
/// <list type="bullet">
/// <item>面板 → App：<c>{"cmd":"toggleHidden"}</c>、<c>{"cmd":"jobAction","key":"claude:…","arg":"切過去"}</c>…
///   只接受 <see cref="Commands"/> 裡的名字，其他的一律不理。面板只能「按按鈕」，要做什麼由 App 決定，
///   面板裡的網頁不能讓 App 執行任何指令。</item>
/// <item>App → 面板：<c>{"type":"state",…}</c>，目前的開關、保持電腦醒著、所有的工作（<see cref="JobJson"/>）。
///   工作的文字（回覆、盯網頁抓到的字）來自外面：面板一律當純文字顯示。</item>
/// </list>
/// </summary>
public static class PanelProtocol
{
    /// <summary>面板可以送來的要求。</summary>
    public static readonly IReadOnlySet<string> Commands = new HashSet<string>(StringComparer.Ordinal)
    {
        "ready",        // 面板載入好了，請送目前的狀態
        "close",        // 收起面板
        "pin",          // 釘住／取消釘住（arg：on/off）
        "drag",         // 釘住時拖動面板
        "toggleHidden", // 顯示／隱藏寵物
        "toggleFocus",  // 專注模式
        "summon",       // 叫過來
        "search",       // 搜尋檔案
        "flows",        // 管理流程
        "studio",       // 寵物工作室
        "menu",         // 完整選單（原本的系統匣選單）
        "keepAwake",    // 保持電腦醒著的模式（arg：off/flows/always）
        "keepAwakeFor", // 暫時保持（arg：1h/4h/morning/cancel）
        "open",         // 展開一份工作（= 看過了；key）
        "fold",         // 收起展開的工作
        "jobAction",    // 工作的按鈕（key、arg = 按鈕上的字）
        "memory",       // 記憶體分頁打開／收起（arg：on/off；打開時才掃描每個程式）
        "memEnd",       // 結束一個程式（key = 程式的 key：先好好關，關不掉再問）
        "memForce",     // 強制結束還沒關掉的（key = 程式的 key）
        "memKeep",      // 不強制結束了（key = 程式的 key）
        "memEndPid",    // 強制結束一個行程（key = pid）
        "memAlert",     // 記憶體提醒（arg：off/80/85/90/95）
    };

    /// <summary>key、arg 最長多少字（工作的 key 最長 120 字，見 <see cref="SignalPayloads"/>）。</summary>
    public const int MaxKey = 200, MaxArg = 100;

    /// <summary>讀面板送來的訊息；看不懂、不認識的要求、太長的參數 = null。</summary>
    public static PanelCommand? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 4096) return null;
        JsonObject? o;
        try { o = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
        if (o == null || ClaudeHooks.Str(o["cmd"]) is not { } cmd || !Commands.Contains(cmd)) return null;
        var key = ClaudeHooks.Str(o["key"]);
        var arg = ClaudeHooks.Str(o["arg"]);
        if (key is { Length: > MaxKey } || arg is { Length: > MaxArg }) return null;
        if (cmd is "open" or "jobAction" or "memEnd" or "memForce" or "memKeep" or "memEndPid" && string.IsNullOrEmpty(key)) return null;
        if (cmd == "memEndPid" && !int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
        if (cmd == "jobAction" && string.IsNullOrEmpty(arg)) return null;
        return new PanelCommand(cmd, key, arg);
    }

    /// <summary>面板上工作的順序：等你的（需要你、完成、失敗）在最上面，再來是進行中，其他的照最後更新的時間。</summary>
    public static IEnumerable<Job> Order(IEnumerable<Job> jobs)
        => jobs.Where(j => !j.Ended)
            .OrderByDescending(j => j.Pending)
            .ThenBy(j => j.State == JobState.Working ? 0 : 1)
            .ThenByDescending(j => j.Updated);

    /// <summary>一份工作在面板上的樣子。<paramref name="actions"/> = 可以按的按鈕（和小卡一樣）。</summary>
    public static JsonObject JobJson(Job j, string? petName, string? petImage, IEnumerable<string> actions, string kindName, DateTime now)
    {
        var history = new JsonArray();
        foreach (var h in j.History.Reverse().Take(15))
            history.Add(new JsonObject
            {
                ["time"] = h.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ["state"] = Job.StateName(h.State),
                ["text"] = h.Text ?? "",
            });
        var o = new JsonObject
        {
            ["key"] = j.Key,
            ["kind"] = kindName,
            ["title"] = j.Title,
            ["state"] = SignalPayloads.StateText(j.State),
            ["stateName"] = Job.StateName(j.State),
            ["text"] = j.Text ?? "",
            ["detail"] = j.Detail ?? "",
            ["pending"] = j.Pending,
            ["seen"] = j.Seen && j.State is JobState.NeedsYou or JobState.Done or JobState.Failed,
            ["since"] = Ago(now - j.StateSince),
            ["history"] = history,
            ["actions"] = new JsonArray(actions.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
        };
        if (j.Progress is { } p) o["progress"] = Math.Round(Math.Clamp(p, 0, 1), 3);
        if (petName != null)
        {
            o["pet"] = petName;
            if (petImage != null) o["petImage"] = petImage;
        }
        return o;
    }

    /// <summary>「剛剛」「3 分鐘前」…</summary>
    public static string Ago(TimeSpan t)
        => t.TotalSeconds < 60 ? "剛剛"
            : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} 分鐘前"
            : t.TotalHours < 24 ? $"{(int)t.TotalHours} 小時前"
            : $"{(int)t.TotalDays} 天前";
}

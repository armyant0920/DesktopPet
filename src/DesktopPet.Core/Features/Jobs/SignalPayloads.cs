using System.Text.Json.Nodes;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>
/// 其他來源的回報格式：
/// <list type="bullet">
/// <item>瀏覽器擴充功能（claude.ai）：<c>{"conversation":"…","tab":12,"title":"…","state":"working","text":"…"}</c></item>
/// <item>任何程式（建置腳本、CI…）：<c>{"job":"build","state":"done","title":"建置","text":"成功","progress":0.5}</c></item>
/// </list>
/// state：idle、working、needs-you、done、failed；"ended": true = 這份工作結束了。
/// </summary>
public static class SignalPayloads
{
    /// <summary>文字 → 狀態（也接受幾個常見的別名）；看不懂 = null。</summary>
    public static JobState? ParseState(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "idle" or "none" => JobState.Idle,
        "working" or "busy" or "running" or "start" or "started" => JobState.Working,
        "needs-you" or "needs_you" or "needsyou" or "attention" or "waiting" or "input" => JobState.NeedsYou,
        "done" or "success" or "succeeded" or "ok" or "finished" => JobState.Done,
        "failed" or "fail" or "error" or "failure" => JobState.Failed,
        _ => null,
    };

    /// <summary>瀏覽器擴充功能的回報（每個 claude.ai 對話是一份工作）。</summary>
    public static JobSignal? Web(JsonObject p)
    {
        var conv = ClaudeHooks.Str(p["conversation"]);
        var tab = p["tab"] is JsonValue tv && tv.TryGetValue<long>(out var t) ? t : (long?)null;
        if (string.IsNullOrWhiteSpace(conv) && tab == null) return null;
        var key = "web:" + (string.IsNullOrWhiteSpace(conv) ? "tab" + tab : Safe(conv, 80));
        var title = ClaudeHooks.Str(p["title"]);
        return new JobSignal(key, JobKind.Web, ParseState(ClaudeHooks.Str(p["state"])))
        {
            Title = string.IsNullOrWhiteSpace(title) ? null : ClaudeHooks.Cap(title.Trim(), 60),
            Text = ClaudeHooks.Str(p["text"]) is { Length: > 0 } text ? ClaudeHooks.Cap(text, 60) : null,
            Detail = ClaudeHooks.Str(p["detail"]) is { Length: > 0 } d ? ClaudeHooks.Cap(d, 4000) : null,
            Ended = p["ended"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e,
            Group = "claude.ai",
            Place = PlaceOf(p["place"]),
        };
    }

    /// <summary>
    /// 擴充功能附上的瀏覽器視窗位置：<c>"place":{"left":0,"top":0,"width":1280,"height":800,"title":"分頁標題"}</c>。
    /// 數字不合理（太小、太大）就當作沒有。
    /// </summary>
    public static WindowHint? PlaceOf(JsonNode? node)
    {
        if (node is not JsonObject o) return null;
        static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) && Math.Abs(d) < 100000 ? d : null;
        if (Num(o["left"]) is not { } l || Num(o["top"]) is not { } t || Num(o["width"]) is not { } w || Num(o["height"]) is not { } h) return null;
        if (w < 50 || h < 50) return null;
        var title = ClaudeHooks.Str(o["title"]);
        return new WindowHint(l, t, w, h, string.IsNullOrWhiteSpace(title) ? null : ClaudeHooks.Cap(title.Trim(), 200));
    }

    /// <summary>
    /// 瀏覽器擴充功能的盯哨（下載完成、網頁上盯著的東西變了）：
    /// <c>{"watch":"el-3","title":"商品價格","state":"done","text":"1,280 → 1,180"}</c>。
    /// 可以加 <c>"pet":"mochi"</c>（交給哪一種寵物；空字串 = 不指定）、<c>"quiet":true</c>（只顯示對話框，不跳起來）、
    /// <c>"place":{…}</c>（網頁所在的瀏覽器視窗，見 <see cref="PlaceOf"/>）。
    /// 點寵物時由擴充功能切到那個分頁（或打開下載的資料夾）。
    /// </summary>
    public static JobSignal? Watch(JsonObject p)
    {
        var id = ClaudeHooks.Str(p["watch"]);
        if (string.IsNullOrWhiteSpace(id)) return null;
        double? progress = p["progress"] is JsonValue pv && pv.TryGetValue<double>(out var d) ? d : null;
        var title = ClaudeHooks.Str(p["title"]);
        return new JobSignal("watch:" + Safe(id, 80), JobKind.Watch, ParseState(ClaudeHooks.Str(p["state"])))
        {
            Title = string.IsNullOrWhiteSpace(title) ? null : ClaudeHooks.Cap(title.Trim(), 60),
            Text = ClaudeHooks.Str(p["text"]) is { Length: > 0 } text ? ClaudeHooks.Cap(text, 120) : null,
            Detail = ClaudeHooks.Str(p["detail"]) is { Length: > 0 } det ? ClaudeHooks.Cap(det, 4000) : null,
            Progress = progress is { } pr && double.IsFinite(pr) ? Math.Clamp(pr, 0, 1) : null,
            Ended = p["ended"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e,
            // 同一個盯哨優先交給上次負責的寵物（每個聊天對象有固定的寵物）
            Group = "watch:" + Safe(id, 80),
            Pet = p["pet"] is JsonValue pt && pt.TryGetValue<string>(out var pet) ? Safe(pet, 64) : null,
            Quiet = p["quiet"] is JsonValue qv && qv.TryGetValue<bool>(out var q) ? q : null,
            Place = PlaceOf(p["place"]),
        };
    }

    /// <summary>一般程式的回報（<c>DesktopPet.exe signal --job build --state done</c> 或 POST /v1/signal）。</summary>
    public static JobSignal? Generic(JsonObject p)
    {
        var job = ClaudeHooks.Str(p["job"]);
        if (string.IsNullOrWhiteSpace(job)) return null;
        double? progress = p["progress"] is JsonValue pv && pv.TryGetValue<double>(out var d) ? d : null;
        var title = ClaudeHooks.Str(p["title"]);
        return new JobSignal("signal:" + Safe(job, 64), JobKind.Signal, ParseState(ClaudeHooks.Str(p["state"])))
        {
            Title = ClaudeHooks.Cap(string.IsNullOrWhiteSpace(title) ? job.Trim() : title.Trim(), 60),
            Text = ClaudeHooks.Str(p["text"]) is { Length: > 0 } text ? ClaudeHooks.Cap(text, 80) : null,
            Detail = ClaudeHooks.Str(p["detail"]) is { Length: > 0 } det ? ClaudeHooks.Cap(det, 4000) : null,
            Progress = progress,
            Ended = p["ended"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e,
            Group = ClaudeHooks.Str(p["group"]),
        };
    }

    /// <summary>狀態 → 文字（<see cref="ParseState"/> 的反向）。</summary>
    public static string StateText(JobState s) => s switch
    {
        JobState.Working => "working",
        JobState.NeedsYou => "needs-you",
        JobState.Done => "done",
        JobState.Failed => "failed",
        _ => "idle",
    };

    /// <summary>
    /// 本機轉送：<c>DesktopPet.exe signal claude-code</c> 在自己的行程裡把 hook 的內容轉成 <see cref="JobSignal"/>，
    /// 只把整理好的幾個欄位送給 App（不會把整個 hook 內容、工具的輸入傳過去）。
    /// </summary>
    public static JsonObject ToRelay(JobSignal s)
    {
        var o = new JsonObject
        {
            ["key"] = s.Key,
            ["kind"] = s.Kind == JobKind.ClaudeCode ? "claude-code" : "signal",
        };
        if (s.State is { } st) o["state"] = StateText(st);
        if (s.Title != null) o["title"] = s.Title;
        if (s.Text != null) o["text"] = s.Text;
        if (s.Detail != null) o["detail"] = s.Detail;
        if (s.Progress != null) o["progress"] = s.Progress;
        if (s.Ended) o["ended"] = true;
        if (s.Window != 0) o["window"] = s.Window;
        if (s.Group != null) o["group"] = s.Group;
        return o;
    }

    /// <summary>讀回 <see cref="ToRelay"/> 的內容；只接受 Claude Code 與一般 signal 的工作（指令、計時只能由 App 自己建立）。</summary>
    public static JobSignal? FromRelay(JsonObject p)
    {
        var key = ClaudeHooks.Str(p["key"]);
        if (string.IsNullOrWhiteSpace(key)) return null;
        var kind = ClaudeHooks.Str(p["kind"]) switch
        {
            "claude-code" when key.StartsWith("claude:", StringComparison.Ordinal) => JobKind.ClaudeCode,
            "signal" when key.StartsWith("signal:", StringComparison.Ordinal) => JobKind.Signal,
            _ => (JobKind?)null,
        };
        if (kind == null) return null;
        var title = ClaudeHooks.Str(p["title"]);
        return new JobSignal(Safe(key, 120), kind.Value, ParseState(ClaudeHooks.Str(p["state"])))
        {
            Title = string.IsNullOrWhiteSpace(title) ? null : ClaudeHooks.Cap(title.Trim(), 60),
            Text = ClaudeHooks.Str(p["text"]) is { Length: > 0 } text ? ClaudeHooks.Cap(text, 80) : null,
            Detail = ClaudeHooks.Str(p["detail"]) is { Length: > 0 } d ? ClaudeHooks.Cap(d, 4000) : null,
            Progress = p["progress"] is JsonValue pv && pv.TryGetValue<double>(out var pr) ? pr : null,
            Ended = p["ended"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e,
            Window = p["window"] is JsonValue wv && wv.TryGetValue<long>(out var w) ? w : 0,
            Group = ClaudeHooks.Str(p["group"]),
        };
    }

    private static string Safe(string s, int max)
    {
        var t = new string(s.Trim().Where(c => !char.IsControl(c)).ToArray());
        return t.Length > max ? t[..max] : t;
    }
}

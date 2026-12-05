using System.Text.Json.Nodes;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>
/// Claude Code 的 hooks：把 hook 事件（stdin 收到的 JSON）換成工作狀態，
/// 以及在 ~/.claude/settings.json 加上、拿掉我們的 hook（不動到使用者其他的設定）。
/// <para>
/// 事件與狀態：UserPromptSubmit、PostToolUse → 進行中；PermissionRequest、Notification（要核准、要回答）→ 需要你；
/// Stop → 完成（附上最後的回覆）；StopFailure → 失敗；SessionEnd → 結束。
/// </para>
/// 我們的 hook 一律是 async（在背景執行，不會拖慢 Claude），而且不輸出任何東西、不做任何決定。
/// </summary>
public static class ClaudeHooks
{
    /// <summary>我們會加上的 hook 事件。</summary>
    public static readonly string[] Events =
    {
        "UserPromptSubmit", "PostToolUse", "PermissionRequest", "Notification", "Stop", "StopFailure", "SessionEnd",
    };

    /// <summary>hook 指令的參數（App 的執行檔 + 這些參數）。</summary>
    public static readonly string[] Args = { "signal", "claude-code" };

    /// <summary>Notification 裡表示「需要你」的類型。</summary>
    private static readonly HashSet<string> NeedsYouTypes = new(StringComparer.Ordinal)
    {
        "permission_prompt", "elicitation_dialog", "elicitation_url_dialog", "agent_needs_input",
    };

    // ───────── 事件 → 狀態 ─────────

    /// <summary>
    /// 把一個 hook 事件換成回報；不需要回報的事件（例如 idle_prompt、其他通知）回傳 null。
    /// <paramref name="window"/>：Claude Code 所在的終端機視窗（不知道 = 0）。
    /// </summary>
    public static JobSignal? ToSignal(JsonObject p, long window = 0)
    {
        var session = Str(p["session_id"]);
        var ev = Str(p["hook_event_name"]);
        if (string.IsNullOrEmpty(session) || string.IsNullOrEmpty(ev)) return null;
        var cwd = Str(p["cwd"]);
        string title = Str(p["session_title"]) is { Length: > 0 } t ? t : FolderName(cwd) ?? "Claude Code";
        var s = new JobSignal("claude:" + session, JobKind.ClaudeCode, null) { Title = title, Group = cwd, Window = window };

        switch (ev)
        {
            case "SessionStart":
                return s;
            case "UserPromptSubmit":
                return s with
                {
                    State = JobState.Working,
                    Text = "收到，開始做",
                    Detail = Str(p["prompt"]) is { Length: > 0 } prompt ? "你說：" + Cap(prompt, 1000) : null,
                    Progress = null,
                };
            case "PostToolUse":
                return s with { State = JobState.Working, Text = ToolText(p) };
            case "PermissionRequest":
                return s with { State = JobState.NeedsYou, Text = "要你核准：" + ToolText(p) };
            case "Notification":
            {
                var type = Str(p["notification_type"]) ?? "";
                if (!NeedsYouTypes.Contains(type)) return null;
                var msg = Str(p["message"]);
                return s with
                {
                    State = JobState.NeedsYou,
                    Text = type == "permission_prompt" ? "等你核准" : "等你回答",
                    Detail = msg,
                };
            }
            case "Stop":
            {
                var last = Str(p["last_assistant_message"]);
                return s with
                {
                    State = JobState.Done,
                    Text = last is { Length: > 0 } ? FirstLine(last, 40) : "做完了",
                    Detail = last is { Length: > 0 } ? Cap(last, 4000) : null,
                };
            }
            case "StopFailure":
            {
                var err = Str(p["error"]) ?? Str(p["message"]) ?? Str(p["reason"]);
                return s with { State = JobState.Failed, Text = "這一輪出錯了", Detail = err };
            }
            case "SessionEnd":
                return s with { Ended = true };
            default:
                return null;
        }
    }

    /// <summary>工具的簡短說明：「Bash：npm test」「Edit：Program.cs」。</summary>
    public static string ToolText(JsonObject p)
    {
        var tool = Str(p["tool_name"]) ?? "工具";
        if (tool.StartsWith("mcp__", StringComparison.Ordinal)) tool = tool.Split("__").Last();
        var input = p["tool_input"] as JsonObject;
        string? what = Str(input?["description"]) ?? Str(input?["command"]);
        if (what == null && Str(input?["file_path"]) is { } fp) what = Path.GetFileName(fp.Replace('\\', '/'));
        what ??= Str(input?["pattern"]) ?? Str(input?["url"]) ?? Str(input?["query"]) ?? Str(input?["prompt"]);
        return what is { Length: > 0 } ? $"{tool}：{FirstLine(what, 36)}" : tool;
    }

    // ───────── settings.json ─────────

    /// <summary>這個 hook 是我們加的嗎（指令是 DesktopPet.exe、參數是 signal claude-code）。</summary>
    public static bool IsOurs(JsonNode? handler)
    {
        if (handler is not JsonObject h) return false;
        var cmd = Str(h["command"]) ?? "";
        bool exe = cmd.Replace('\\', '/').Split('/').Last().Trim('"').Equals("DesktopPet.exe", StringComparison.OrdinalIgnoreCase)
            || cmd.Contains("DesktopPet", StringComparison.OrdinalIgnoreCase) && cmd.Contains("signal", StringComparison.Ordinal);
        if (!exe) return false;
        return h["args"] is not JsonArray a || a.Any(x => Str(x) == "signal");
    }

    /// <summary>每個事件都已經有指向 <paramref name="exePath"/> 的 hook。</summary>
    public static bool IsInstalled(JsonObject settings, string exePath)
    {
        if (settings["hooks"] is not JsonObject hooks) return false;
        foreach (var ev in Events)
        {
            if (hooks[ev] is not JsonArray groups) return false;
            bool found = groups.OfType<JsonObject>().SelectMany(g => (g["hooks"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                .Any(h => IsOurs(h) && string.Equals(Str(h["command"]), exePath, StringComparison.OrdinalIgnoreCase));
            if (!found) return false;
        }
        return true;
    }

    /// <summary>我們的 hook 長這樣（給預覽、複製用）。</summary>
    public static JsonObject Handler(string exePath) => new()
    {
        ["type"] = "command",
        ["command"] = exePath,
        ["args"] = new JsonArray(Args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
        ["async"] = true,
    };

    /// <summary>
    /// 加上我們的 hook（回傳新的設定，不修改傳進來的）：先拿掉舊的（例如程式搬過位置），再每個事件加一組。
    /// 使用者自己的 hook 和其他設定原封不動。
    /// </summary>
    public static JsonObject Install(JsonObject settings, string exePath)
    {
        var s = Uninstall(settings);
        if (s["hooks"] is not JsonObject hooks)
        {
            hooks = new JsonObject();
            s["hooks"] = hooks;
        }
        foreach (var ev in Events)
        {
            if (hooks[ev] is not JsonArray groups)
            {
                groups = new JsonArray();
                hooks[ev] = groups;
            }
            groups.Add(new JsonObject { ["hooks"] = new JsonArray(Handler(exePath)) });
        }
        return s;
    }

    /// <summary>拿掉我們的 hook（回傳新的設定）。只拿掉我們的；因此變空的群組、事件才一起拿掉。</summary>
    public static JsonObject Uninstall(JsonObject settings)
    {
        var s = (JsonObject)settings.DeepClone();
        if (s["hooks"] is not JsonObject hooks) return s;
        foreach (var (ev, node) in hooks.ToList())
        {
            if (node is not JsonArray groups) continue;
            bool touched = false;
            foreach (var g in groups.OfType<JsonObject>().ToList())
            {
                if (g["hooks"] is not JsonArray hs) continue;
                foreach (var h in hs.Where(IsOurs).ToList())
                {
                    hs.Remove(h);
                    touched = true;
                }
                if (touched && hs.Count == 0) groups.Remove(g);
            }
            if (touched && groups.Count == 0) hooks.Remove(ev);
        }
        if (hooks.Count == 0 && settings["hooks"] is JsonObject { Count: > 0 }) s.Remove("hooks");
        return s;
    }

    // ───────── 小工具 ─────────

    public static string? Str(JsonNode? n)
        => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static string? FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var name = path.Replace('\\', '/').TrimEnd('/').Split('/').LastOrDefault();
        return string.IsNullOrEmpty(name) ? path : name;
    }

    /// <summary>第一個有字的行，太長就截斷。</summary>
    public static string FirstLine(string text, int max)
    {
        var line = text.Split('\n').Select(l => l.Trim().TrimStart('#', '*', '-', '>', ' ').Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > max ? line[..max] + "…" : line;
    }

    internal static string Cap(string text, int max) => text.Length > max ? text[..max] + "…" : text;
}

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Features.Flows;

/// <summary>API 的回應（Body 最多讀 <see cref="HttpRunner.MaxBody"/>）。</summary>
public sealed record HttpReply(int Status, string Reason, string Body, IReadOnlyDictionary<string, string> Headers, TimeSpan Elapsed, bool Truncated = false)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>送出 HTTP 步驟、判斷成功、再試、取值。</summary>
public static class HttpRunner
{
    public const int MaxBody = 1 << 20;

    private static readonly Lazy<HttpClient> Client = new(() => new HttpClient(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        // 標頭裡有中文時用 UTF-8（預設只能是 ASCII）
        RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
    })
    { Timeout = Timeout.InfiniteTimeSpan });

    /// <summary>真的送出（逾時丟出 <see cref="TimeoutException"/>）。</summary>
    public static async Task<HttpReply> SendAsync(HttpCall call, TimeSpan timeout, CancellationToken cancel)
    {
        using var req = new HttpRequestMessage(new HttpMethod(call.Method), call.Url);
        if (call.Body != null)
        {
            req.Content = new ByteArrayContent(call.Body);
            if (call.ContentType != null) req.Content.Headers.TryAddWithoutValidation("Content-Type", call.ContentType);
        }
        foreach (var (k, v) in call.Headers)
            if (!req.Headers.TryAddWithoutValidation(k, v)) req.Content?.Headers.TryAddWithoutValidation(k, v);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(timeout);
        var sw = Stopwatch.StartNew();
        try
        {
            using var resp = await Client.Value.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var buf = new MemoryStream();
            var chunk = new byte[16384];
            bool truncated = false;
            int n;
            while ((n = await stream.ReadAsync(chunk, cts.Token).ConfigureAwait(false)) > 0)
            {
                int take = Math.Min(n, MaxBody - (int)buf.Length);
                buf.Write(chunk, 0, take);
                if (take < n)
                {
                    truncated = true;
                    break;
                }
            }
            var encoding = Encoding.UTF8;
            if (resp.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs)
            {
                try { encoding = Encoding.GetEncoding(cs.Trim('"')); } catch (ArgumentException) { }
            }
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in resp.Headers.Concat(resp.Content.Headers)) headers[h.Key] = string.Join(", ", h.Value);
            return new HttpReply((int)resp.StatusCode, resp.ReasonPhrase ?? "", encoding.GetString(buf.GetBuffer(), 0, (int)buf.Length), headers, sw.Elapsed, truncated);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new TimeoutException($"{timeout.TotalSeconds:0} 秒沒有回應");
        }
    }

    /// <summary>
    /// 執行一個 HTTP 步驟：送出 → 狀態碼 2xx（而且回應裡有 <see cref="HttpStep.Expect"/>）才算成功 →
    /// 沒成功時照 <see cref="HttpStep.Retries"/> 再試 → 取值。結果用 <see cref="CommandResult"/> 表示，小卡、記錄和指令一樣顯示。
    /// </summary>
    /// <param name="overall">整個步驟（包含再試）最多多久（null = 不限）。</param>
    public static async Task<(CommandResult Result, Dictionary<string, string> Values)> RunAsync(HttpStep step, HttpCall call,
        Func<HttpCall, TimeSpan, CancellationToken, Task<HttpReply>>? send, Action<string>? onLine, TimeSpan? overall, CancellationToken cancel)
    {
        send ??= SendAsync;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sw = Stopwatch.StartNew();
        var lines = new List<string>();
        // 回應的內容只放進小卡（tail），頭上只顯示狀態、再試、取值這幾行
        void Line(string s, bool show = true)
        {
            s = HttpTemplate.Mask(s, call.Secrets);
            lines.Add(s);
            if (lines.Count > 40) lines.RemoveAt(0);
            if (show) try { onLine?.Invoke(s); } catch { }
        }
        CommandResult Done(CommandResult r) => r with { Tail = string.Join("\n", lines), Duration = sw.Elapsed };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (overall is { } o) cts.CancelAfter(o);
        CommandResult Stopped() => Done(new CommandResult { ExitCode = -1, Cancelled = cancel.IsCancellationRequested, TimedOut = !cancel.IsCancellationRequested });

        int attempts = Math.Max(0, step.Retries) + 1;
        HttpReply? reply = null;
        string? why = null;
        for (int a = 1; a <= attempts; a++)
        {
            reply = null;
            try
            {
                reply = await send(call, TimeSpan.FromSeconds(Math.Clamp(step.TimeoutSeconds, 1, 600)), cts.Token).ConfigureAwait(false);
                why = Verdict(step, reply);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return (Stopped(), values);
            }
            catch (Exception ex)
            {
                why = Describe(ex, call.Url);
            }
            if (why == null) break;
            if (a < attempts)
            {
                Line($"{why}；{step.RetrySeconds} 秒後再試（{a}/{attempts - 1}）");
                try { await Task.Delay(TimeSpan.FromSeconds(step.RetrySeconds), cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return (Stopped(), values); }
            }
        }

        if (reply == null)
        {
            Line(why ?? "沒有回應");
            return (Done(new CommandResult { ExitCode = -1, StartError = HttpTemplate.Mask(why ?? "沒有回應", call.Secrets) }), values);
        }

        var status = $"HTTP {reply.Status} {reply.Reason}".TrimEnd() + $"（{reply.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} 秒）";
        Line(status);
        foreach (var l in Preview(reply.Body, 12)) Line("  " + l, show: false);
        if (reply.Truncated) Line($"  （回應太長，只讀了前 {MaxBody / 1024} KB）", show: false);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reply.Body)));

        if (why != null)
        {
            Line(why);
            return (Done(new CommandResult
            {
                ExitCode = reply.Status >= 300 ? reply.Status : 1,
                LastLine = HttpTemplate.Mask(why, call.Secrets),
                LastErrorLine = HttpTemplate.Mask(why, call.Secrets),
                OutputHash = hash,
            }), values);
        }

        var shown = new List<string>();
        foreach (var e in step.Extract)
        {
            var name = (e.Name ?? "").Trim();
            if (name.Length == 0) continue;
            if (!JsonPick.TryPick(reply.Body, reply.Headers, e.Value ?? "", out var value))
            {
                var miss = $"回應裡找不到 {e.Value}（要給 {{{name}}}）";
                Line(miss);
                return (Done(new CommandResult { ExitCode = 1, LastLine = miss, LastErrorLine = miss, OutputHash = hash }), values);
            }
            values[name] = value;
            shown.Add(FlowVars.LooksSecret(name) ? $"{{{name}}}（不顯示）" : $"{{{name}}}={FlowVars.Short(value)}");
        }
        string last = status;
        if (shown.Count > 0)
        {
            last = "取出 " + string.Join("、", shown);
            Line(last);
        }
        return (Done(new CommandResult { ExitCode = 0, LastLine = HttpTemplate.Mask(last, call.Secrets), OutputHash = hash }), values);
    }

    /// <summary>算不算成功（null = 成功；不然是原因）。</summary>
    public static string? Verdict(HttpStep step, HttpReply reply)
    {
        if (!reply.IsSuccess) return $"HTTP {reply.Status} {reply.Reason}".TrimEnd();
        if (!string.IsNullOrEmpty(step.Expect) && !reply.Body.Contains(step.Expect, StringComparison.Ordinal))
            return $"HTTP {reply.Status}，回應裡還沒有「{step.Expect}」";
        return null;
    }

    private static string Describe(Exception ex, Uri url) => ex switch
    {
        TimeoutException t => t.Message,
        HttpRequestException h => $"連不上 {url.Host}：" + (h.InnerException?.Message ?? h.Message),
        _ => ex.Message,
    };

    /// <summary>回應的前幾行：JSON 排好版，看起來像金鑰的欄位（token、password…）遮掉。</summary>
    public static List<string> Preview(string body, int maxLines)
    {
        var text = body;
        if (JsonPick.Pretty(body) is { } pretty) text = pretty;
        var lines = text.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        var list = lines.Take(maxLines).Select(l => l.Length > 200 ? l[..200] + "…" : l).ToList();
        if (lines.Count > maxLines) list.Add($"…（還有 {lines.Count - maxLines} 行）");
        return list;
    }
}

/// <summary>從 API 的回應取值。</summary>
public static class JsonPick
{
    /// <summary>
    /// 路徑：<c>data.items[0].id</c>（開頭可以加 <c>$.</c>）、<c>["有點的.名稱"]</c>；
    /// <c>$</c> = 整個回應；<c>header:名稱</c> = 回應的標頭。
    /// 字串取出原本的文字，數字、true／false 是原樣，null 是空的，物件和陣列是 JSON。
    /// </summary>
    public static bool TryPick(string body, IReadOnlyDictionary<string, string>? headers, string path, out string value)
    {
        value = "";
        path = (path ?? "").Trim();
        if (path.StartsWith("header:", StringComparison.OrdinalIgnoreCase))
        {
            var name = path[7..].Trim();
            if (headers != null && headers.TryGetValue(name, out var h))
            {
                value = h;
                return true;
            }
            return false;
        }
        if (path is "$" or "")
        {
            value = body;
            return true;
        }
        if (Segments(path) is not { } segs) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var e = doc.RootElement;
            foreach (var s in segs)
            {
                if (s is int index)
                {
                    if (e.ValueKind != JsonValueKind.Array || index < 0 || index >= e.GetArrayLength()) return false;
                    e = e[index];
                }
                else
                {
                    if (e.ValueKind != JsonValueKind.Object || !TryProperty(e, (string)s, out e)) return false;
                }
            }
            value = e.ValueKind switch
            {
                JsonValueKind.String => e.GetString() ?? "",
                JsonValueKind.Null => "",
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => e.GetRawText(),
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryProperty(JsonElement e, string name, out JsonElement found)
    {
        if (e.TryGetProperty(name, out found)) return true;
        // 名稱的大小寫不一定（Id、id）：完全相同的優先
        foreach (var p in e.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                found = p.Value;
                return true;
            }
        return false;
    }

    /// <summary>a.b[0]["c.d"] → a、b、0、c.d；看不懂 = null。</summary>
    public static List<object>? Segments(string path)
    {
        var list = new List<object>();
        int i = 0;
        if (path.StartsWith('$')) i = 1;
        while (i < path.Length)
        {
            char c = path[i];
            if (c == '.')
            {
                i++;
                continue;
            }
            if (c == '[')
            {
                int close = path.IndexOf(']', i);
                if (close < 0) return null;
                var inner = path[(i + 1)..close].Trim();
                if (inner.Length >= 2 && (inner[0] == '"' || inner[0] == '\'') && inner[^1] == inner[0]) list.Add(inner[1..^1]);
                else if (int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) list.Add(n);
                else return null;
                i = close + 1;
                continue;
            }
            int end = path.IndexOfAny(new[] { '.', '[' }, i);
            if (end < 0) end = path.Length;
            var name = path[i..end].Trim();
            if (name.Length == 0) return null;
            list.Add(name);
            i = end;
        }
        return list.Count == 0 ? null : list;
    }

    /// <summary>排好版的 JSON（<paramref name="mask"/>：看起來像金鑰的欄位遮掉）；不是 JSON = null。</summary>
    public static string? Pretty(string body, bool mask = true)
    {
        var t = body.TrimStart();
        if (t.Length == 0 || (t[0] != '{' && t[0] != '[')) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = HttpTemplate.Relaxed }))
                Write(w, doc.RootElement, null, mask);
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Write(Utf8JsonWriter w, JsonElement e, string? name, bool mask)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in e.EnumerateObject())
                {
                    w.WritePropertyName(p.Name);
                    Write(w, p.Value, p.Name, mask);
                }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in e.EnumerateArray()) Write(w, item, name, mask);
                w.WriteEndArray();
                break;
            case JsonValueKind.String when mask && name != null && FlowVars.LooksSecret(name):
                w.WriteStringValue("●●●");
                break;
            default:
                e.WriteTo(w);
                break;
        }
    }
}

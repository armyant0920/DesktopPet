using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Features.Flows;

/// <summary>標頭、表單欄位、取值：一個名稱和一個值。</summary>
public sealed class HttpField
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";

    public HttpField() { }
    public HttpField(string name, string value)
    {
        Name = name;
        Value = value;
    }
}

/// <summary>
/// 流程的一步：呼叫 API（HTTP 請求）。不經過 cmd、不用自己寫 curl。
/// 網址、標頭、驗證、Body 都可以用 <c>{參數}</c> 與 <c>{secret:金鑰名稱}</c>；
/// 放進去時依位置編碼（<see cref="HttpTemplate"/>）：參數的值改不掉要連到哪裡、多不出標頭或 JSON 欄位。
/// </summary>
public sealed class HttpStep
{
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public List<HttpField> Headers { get; set; } = new();
    /// <summary>驗證：none、bearer（Authorization: Bearer …，JWT 用這個）、basic（帳號＋密碼）、header（自訂標頭，例如 X-Api-Key）。</summary>
    public string Auth { get; set; } = "none";
    /// <summary>basic = 帳號；header = 標頭名稱。</summary>
    public string? AuthName { get; set; }
    /// <summary>bearer = Token；basic = 密碼；header = 值。建議寫 <c>{secret:名稱}</c>（金鑰另外加密保存），或前一步取出的 <c>{token}</c>。</summary>
    public string? AuthValue { get; set; }
    /// <summary>Body：none、json、form（一行一個「名稱=值」）、text。</summary>
    public string BodyType { get; set; } = "none";
    public string Body { get; set; } = "";
    /// <summary>text 的 Content-Type（空的 = text/plain; charset=utf-8）。</summary>
    public string? ContentType { get; set; }
    /// <summary>除了狀態碼 2xx，回應裡還要有這段文字才算成功（空的 = 不看）。</summary>
    public string? Expect { get; set; }
    /// <summary>從回應取值給後面的步驟：名稱 = 路徑（<see cref="JsonPick"/>：data.items[0].id、header:Location、$ = 整個回應）。</summary>
    public List<HttpField> Extract { get; set; } = new();
    /// <summary>沒成功時再試幾次（0 = 不再試）。配合 <see cref="Expect"/> 可以一直查到 API 做完為止。</summary>
    public int Retries { get; set; }
    /// <summary>再試之前等幾秒。</summary>
    public int RetrySeconds { get; set; } = 10;
    /// <summary>一次請求最多等幾秒。</summary>
    public int TimeoutSeconds { get; set; } = 30;

    public void Normalize()
    {
        Method = string.IsNullOrWhiteSpace(Method) ? "GET" : Method.Trim().ToUpperInvariant();
        Url ??= "";
        Headers ??= new();
        Headers.RemoveAll(h => h == null);
        foreach (var h in Headers)
        {
            h.Name ??= "";
            h.Value ??= "";
        }
        Extract ??= new();
        Extract.RemoveAll(h => h == null);
        foreach (var h in Extract)
        {
            h.Name ??= "";
            h.Value ??= "";
        }
        Auth = HttpTemplate.AuthKinds.Contains(Auth) ? Auth : "none";
        BodyType = HttpTemplate.BodyKinds.Contains(BodyType) ? BodyType : "none";
        Body ??= "";
        Retries = Math.Clamp(Retries, 0, 1000);
        RetrySeconds = Math.Clamp(RetrySeconds, 1, 3600);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 1, 600);
    }
}

/// <summary>展開好、可以送出的請求。</summary>
public sealed record HttpCall
{
    public string Method { get; init; } = "GET";
    public Uri Url { get; init; } = new("http://localhost/");
    public List<KeyValuePair<string, string>> Headers { get; init; } = new();
    public byte[]? Body { get; init; }
    public string? ContentType { get; init; }
    /// <summary>用到的金鑰與 Token 的值：顯示、記錄時遮掉。</summary>
    public List<string> Secrets { get; init; } = new();

    /// <summary>給人看的一行（金鑰遮掉）。</summary>
    public string Display => HttpTemplate.Mask($"{Method} {Url.AbsoluteUri}", Secrets);
}

/// <summary>
/// 把 HTTP 步驟的設定展開成請求。<b>參數的值是資料</b>（檔名、資料夾名稱、腳本或 API 給的值都可能來自外面），依位置編碼：
/// <list type="bullet">
/// <item>網址：<c>https://主機</c> 這一段不能用參數（改不掉要連到哪裡）；路徑、<c>?</c> 後面的值做網址編碼（<c>/</c>、<c>&amp;</c> 也編碼）。</item>
/// <item>標頭、驗證：值不能有換行（多不出標頭）。</item>
/// <item>JSON：寫在 <c>"…"</c> 裡的值做 JSON 跳脫；寫在引號外面的值，本身是一個完整的 JSON 值（數字、true、陣列…）才原樣放，不然當成字串。展開後必須是正確的 JSON。</item>
/// <item>表單：每個值各自編碼。</item>
/// </list>
/// 沒有值的 <c>{名稱}</c>、找不到的金鑰：不送出（算失敗、說明原因）。
/// </summary>
public static class HttpTemplate
{
    public static readonly string[] Methods = { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS" };
    public static readonly string[] AuthKinds = { "none", "bearer", "basic", "header" };
    public static readonly string[] BodyKinds = { "none", "json", "form", "text" };

    /// <summary>{名稱} 或 {secret:金鑰名稱}。</summary>
    private static readonly Regex Token = new(@"\{(?:secret:(?<s>[^{}\r\n]{1,60})|(?<v>[A-Za-z_][A-Za-z0-9_]{0,39}))\}", RegexOptions.CultureInvariant);
    private static readonly Regex HeaderName = new(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$", RegexOptions.CultureInvariant);

    internal static readonly JavaScriptEncoder Relaxed = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
    private static readonly JsonSerializerOptions JsonOut = new() { Encoder = Relaxed };

    /// <summary>金鑰的名稱：1～60 個字，不能有大括號、換行。</summary>
    public static bool IsSecretName(string? name)
        => name != null && name.Trim().Length is > 0 and <= 60 && name.IndexOfAny(new[] { '{', '}', '\r', '\n' }) < 0;

    /// <summary>設定裡用到的金鑰名稱。</summary>
    public static List<string> SecretNames(HttpStep s)
        => Texts(s).SelectMany(t => Token.Matches(t).Where(m => m.Groups["s"].Success).Select(m => m.Groups["s"].Value.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>設定裡用到的參數名稱（不含金鑰）。</summary>
    public static List<string> VarNames(HttpStep s)
        => Texts(s).SelectMany(t => Token.Matches(t).Where(m => m.Groups["v"].Success).Select(m => m.Groups["v"].Value))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static IEnumerable<string> Texts(HttpStep s)
    {
        yield return s.Url ?? "";
        foreach (var h in s.Headers ?? new()) yield return h.Value ?? "";
        yield return s.AuthName ?? "";
        yield return s.AuthValue ?? "";
        if (s.BodyType != "none") yield return s.Body ?? "";
    }

    /// <summary>把字串裡的金鑰換成 ●●●。</summary>
    public static string Mask(string text, IEnumerable<string> secrets)
    {
        foreach (var s in secrets.Where(s => s.Length >= 3).OrderByDescending(s => s.Length))
            text = text.Replace(s, "●●●", StringComparison.Ordinal);
        return text;
    }

    /// <summary>設定有沒有問題（不用真的參數值：每個參數、金鑰都當作有值）。</summary>
    public static List<string> Check(HttpStep step)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(step.Url)) list.Add("請輸入網址");
        else if (Build(step, _ => "1", _ => "x", out var problem) == null) list.Add(problem!);
        foreach (var e in step.Extract)
        {
            if (string.IsNullOrWhiteSpace(e.Name) && string.IsNullOrWhiteSpace(e.Value)) continue;
            if (!Jobs.PetMarkers.IsName(e.Name.Trim())) list.Add($"取值的名稱「{e.Name}」只能用英文字母、數字、底線（開頭不能是數字）");
            else if (FlowVars.IsBuiltIn(e.Name.Trim())) list.Add($"取值的名稱「{e.Name}」是內建的參數，請換一個");
            if (string.IsNullOrWhiteSpace(e.Value)) list.Add($"取值「{e.Name}」沒有寫要取哪裡（例如 data.id）");
        }
        return list;
    }

    /// <summary>用參數展開成請求；有問題時回傳 null，<paramref name="problem"/> 說明原因。</summary>
    /// <param name="secret">用名稱找金鑰（null = 沒有這個金鑰）。</param>
    public static HttpCall? Build(HttpStep step, IReadOnlyDictionary<string, string> vars, Func<string, string?>? secret, out string? problem)
        => Build(step, name => vars.TryGetValue(name, out var v) ? v : null, secret, out problem);

    private static HttpCall? Build(HttpStep step, Func<string, string?> var, Func<string, string?>? secret, out string? problem)
    {
        var x = new Expander(var, secret ?? (_ => null));
        problem = null;
        var method = string.IsNullOrWhiteSpace(step.Method) ? "GET" : step.Method.Trim().ToUpperInvariant();
        if (!HeaderName.IsMatch(method))
        {
            problem = $"方法「{step.Method}」不正確";
            return null;
        }

        // ───── 網址 ─────
        var url = (step.Url ?? "").Trim();
        int scheme = url.IndexOf("://", StringComparison.Ordinal);
        if (scheme <= 0 || !(url[..scheme].Equals("http", StringComparison.OrdinalIgnoreCase) || url[..scheme].Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            problem = "網址要以 http:// 或 https:// 開頭";
            return null;
        }
        int hostEnd = url.IndexOfAny(new[] { '/', '?', '#' }, scheme + 3);
        if (hostEnd < 0) hostEnd = url.Length;
        if (Token.Match(url, 0, hostEnd) is { Success: true })
        {
            problem = "網址的「" + url[..(scheme + 3)] + "主機」這一段不能用參數，請直接寫出來（參數只能放在路徑和 ? 後面）";
            return null;
        }
        var expanded = x.Run(url, "網址", (label, value, _) => Uri.EscapeDataString(value));
        if (expanded == null) return Fail(x, out problem);
        if (!Uri.TryCreate(expanded, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            problem = "網址不正確：" + Mask(expanded, x.Secrets);
            return null;
        }

        // ───── 標頭 ─────
        var headers = new List<KeyValuePair<string, string>>();
        string? contentType = null;
        string? HeaderValue(string text, string header)
            => x.Run(text, "標頭「" + header + "」", (label, value, _) =>
            {
                if (value.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0) return value;
                x.Problem = $"{label} 的值有換行，不能放進標頭「{header}」";
                return null;
            });
        foreach (var h in step.Headers)
        {
            var name = (h.Name ?? "").Trim();
            if (name.Length == 0)
            {
                if (!string.IsNullOrWhiteSpace(h.Value))
                {
                    problem = "有一個標頭沒有名稱";
                    return null;
                }
                continue;
            }
            if (!HeaderName.IsMatch(name))
            {
                problem = $"標頭的名稱「{name}」不正確（不能有空白、冒號、中文）";
                return null;
            }
            var value = HeaderValue(h.Value ?? "", name);
            if (value == null) return Fail(x, out problem);
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = value.Trim();
            else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            else headers.Add(new(name, value.Trim()));
        }

        // ───── 驗證 ─────
        switch (step.Auth)
        {
            case "bearer":
            {
                var token = HeaderValue(step.AuthValue ?? "", "Authorization");
                if (token == null) return Fail(x, out problem);
                token = token.Trim();
                if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = token[7..].Trim();
                if (token.Length == 0)
                {
                    problem = "Bearer Token 是空的";
                    return null;
                }
                x.Secrets.Add(token);
                headers.RemoveAll(kv => kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase));
                headers.Add(new("Authorization", "Bearer " + token));
                break;
            }
            case "basic":
            {
                var user = HeaderValue(step.AuthName ?? "", "Authorization");
                var pass = user == null ? null : HeaderValue(step.AuthValue ?? "", "Authorization");
                if (user == null || pass == null) return Fail(x, out problem);
                if (user.Contains(':'))
                {
                    problem = "帳號不能有冒號（:）";
                    return null;
                }
                if (pass.Length > 0) x.Secrets.Add(pass);
                headers.RemoveAll(kv => kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase));
                headers.Add(new("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass))));
                break;
            }
            case "header":
            {
                var name = (step.AuthName ?? "").Trim();
                if (!HeaderName.IsMatch(name))
                {
                    problem = name.Length == 0 ? "請填驗證用的標頭名稱（例如 X-Api-Key）" : $"標頭的名稱「{name}」不正確";
                    return null;
                }
                var value = HeaderValue(step.AuthValue ?? "", name);
                if (value == null) return Fail(x, out problem);
                if (value.Trim().Length > 0) x.Secrets.Add(value.Trim());
                headers.RemoveAll(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
                headers.Add(new(name, value.Trim()));
                break;
            }
        }

        // ───── Body ─────
        byte[]? body = null;
        switch (step.BodyType)
        {
            case "json":
            {
                var template = step.Body ?? "";
                var inString = JsonStrings(template);
                var json = x.Run(template, "Body", (label, value, at) =>
                {
                    if (inString[at]) return JsonEncodedText.Encode(value, Relaxed).ToString();
                    return IsJsonValue(value) ? value.Trim() : JsonSerializer.Serialize(value, JsonOut);
                });
                if (json == null) return Fail(x, out problem);
                if (json.Trim().Length > 0)
                {
                    try
                    {
                        using var _ = JsonDocument.Parse(json);
                    }
                    catch (JsonException ex)
                    {
                        problem = $"Body 不是正確的 JSON（第 {(ex.LineNumber ?? 0) + 1} 行附近）";
                        return null;
                    }
                }
                body = Encoding.UTF8.GetBytes(json);
                contentType ??= "application/json; charset=utf-8";
                break;
            }
            case "form":
            {
                var pairs = new List<string>();
                var lines = (step.Body ?? "").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].TrimEnd('\r');
                    if (line.Trim().Length == 0) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        problem = $"表單的第 {i + 1} 行要寫成「名稱=值」";
                        return null;
                    }
                    var key = x.Run(line[..eq].Trim(), "表單", (_, v, _) => v);
                    var val = key == null ? null : x.Run(line[(eq + 1)..], "表單", (_, v, _) => v);
                    if (key == null || val == null) return Fail(x, out problem);
                    pairs.Add(WebUtility.UrlEncode(key) + "=" + WebUtility.UrlEncode(val));
                }
                body = Encoding.UTF8.GetBytes(string.Join("&", pairs));
                contentType ??= "application/x-www-form-urlencoded";
                break;
            }
            case "text":
            {
                var text = x.Run(step.Body ?? "", "Body", (_, v, _) => v);
                if (text == null) return Fail(x, out problem);
                body = Encoding.UTF8.GetBytes(text);
                contentType ??= string.IsNullOrWhiteSpace(step.ContentType) ? "text/plain; charset=utf-8" : step.ContentType.Trim();
                break;
            }
        }
        if (contentType != null && contentType.IndexOfAny(new[] { '\r', '\n' }) >= 0)
        {
            problem = "Content-Type 不能有換行";
            return null;
        }

        return new HttpCall
        {
            Method = method,
            Url = uri,
            Headers = headers,
            Body = body,
            ContentType = body == null ? null : contentType,
            Secrets = x.Secrets.Where(s => s.Length > 0).Distinct().ToList(),
        };
    }

    private static HttpCall? Fail(Expander x, out string? problem)
    {
        problem = x.Problem ?? "設定有問題";
        return null;
    }

    /// <summary>一個完整的 JSON 值（數字、true、null、"字串"、陣列、物件）。</summary>
    private static bool IsJsonValue(string value)
    {
        if (value.Trim().Length == 0) return false;
        try
        {
            using var _ = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>每個位置是不是在 JSON 的字串（"…"）裡面。</summary>
    private static bool[] JsonStrings(string text)
    {
        var mask = new bool[text.Length + 1];
        bool inside = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inside)
            {
                if (c == '\\')
                {
                    mask[i] = true;
                    if (i + 1 < text.Length) mask[++i] = true;
                    continue;
                }
                if (c == '"')
                {
                    inside = false;
                    continue;
                }
                mask[i] = true;
            }
            else if (c == '"') inside = true;
        }
        return mask;
    }

    /// <summary>把 {名稱}、{secret:名稱} 換成值；place 決定值怎麼放進去（null = 不能放，<see cref="Problem"/> 說明）。</summary>
    private sealed class Expander
    {
        private readonly Func<string, string?> _var;
        private readonly Func<string, string?> _secret;
        public readonly List<string> Secrets = new();
        public string? Problem;

        public Expander(Func<string, string?> var, Func<string, string?> secret)
        {
            _var = var;
            _secret = secret;
        }

        /// <param name="place">（顯示用的名稱、值、在原本文字裡的位置）→ 放進去的文字。</param>
        public string? Run(string text, string where, Func<string, string, int, string?> place)
        {
            var sb = new StringBuilder(text.Length + 32);
            int pos = 0;
            foreach (Match m in Token.Matches(text))
            {
                sb.Append(text, pos, m.Index - pos);
                pos = m.Index + m.Length;
                string label;
                string? value;
                if (m.Groups["s"].Success)
                {
                    var name = m.Groups["s"].Value.Trim();
                    label = "金鑰「" + name + "」";
                    value = _secret(name);
                    if (value == null)
                    {
                        Problem = $"找不到金鑰「{name}」（在 HTTP 步驟的「金鑰…」裡設定）";
                        return null;
                    }
                    if (value.Length > 0) Secrets.Add(value);
                }
                else
                {
                    var name = m.Groups["v"].Value;
                    label = "{" + name + "}";
                    value = _var(name);
                    if (value == null)
                    {
                        Problem = $"{where}裡的 {label} 沒有值（不是內建的參數，前面的步驟也沒有取出或 ::pet set）";
                        return null;
                    }
                }
                var placed = place(label, value, m.Index);
                if (placed == null)
                {
                    Problem ??= $"{label} 的值不能放進{where}";
                    return null;
                }
                sb.Append(placed);
            }
            sb.Append(text, pos, text.Length - pos);
            return sb.ToString();
        }
    }
}

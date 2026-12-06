using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Features.Flows;

/// <summary>
/// curl 指令 ↔ HTTP 步驟。API 文件、Postman（Code → cURL）、Chrome 開發者工具（Copy as cURL）給的 curl 貼上就能變成設定；
/// 設定也能複製成 curl（bash 格式，給 Postman 匯入、Git Bash、WSL 或問別人用）。
/// 只認得組 API 呼叫需要的選項；其他的略過並說明。
/// </summary>
public static class Curl
{
    private static readonly HashSet<string> NoArg = new(StringComparer.Ordinal)
    {
        "-s", "--silent", "-S", "--show-error", "-L", "--location", "-i", "--include", "-v", "--verbose", "-f", "--fail",
        "--fail-with-body", "-g", "--globoff", "--compressed", "-N", "--no-buffer", "--http1.1", "--http2", "--http1.0",
        "-#", "--progress-bar", "-4", "-6", "--ipv4", "--ipv6", "-j", "--junk-session-cookies", "--location-trusted",
    };

    private static readonly HashSet<string> WithArg = new(StringComparer.Ordinal)
    {
        "-o", "--output", "-w", "--write-out", "--connect-timeout", "--retry", "--retry-delay", "-x", "--proxy", "--cacert",
        "--cert", "-E", "--key", "-c", "--cookie-jar", "-r", "--range", "-T", "--upload-file", "-F", "--form", "--resolve",
        "--limit-rate", "-K", "--config", "--max-redirs", "-U", "--proxy-user",
    };

    /// <summary>短選項後面直接接值（-XPOST、-H'…'）。</summary>
    private static readonly string[] ShortWithValue = { "-X", "-H", "-d", "-u", "-A", "-e", "-b", "-m", "-o", "-w", "-x" };

    /// <summary>瀏覽器自動加的、或由程式自己處理的標頭：貼上時略過。</summary>
    private static bool Noise(string header)
    {
        var h = header.ToLowerInvariant();
        return h is "host" or "content-length" or "connection" or "accept-encoding" or "priority" or "te" or "upgrade-insecure-requests"
            || h.StartsWith("sec-", StringComparison.Ordinal);
    }

    /// <summary>curl 指令 → HTTP 步驟；看不懂（找不到網址）= null。<paramref name="notes"/> 是略過了什麼。</summary>
    public static HttpStep? Parse(string text, out List<string> notes)
    {
        notes = new List<string>();
        var args = Split(text ?? "");
        int i = 0;
        if (args.Count > 0 && (args[0].Equals("curl", StringComparison.OrdinalIgnoreCase) || args[0].Equals("curl.exe", StringComparison.OrdinalIgnoreCase))) i = 1;

        string? method = null, url = null, user = null, contentType = null;
        bool get = false, head = false, json = false;
        int? timeout = null;
        int noise = 0;
        var step = new HttpStep();
        var data = new List<string>();
        var encoded = new List<string>();
        var ignored = new List<string>();

        void Header(string? h)
        {
            if (string.IsNullOrEmpty(h)) return;
            int colon = h.IndexOf(':');
            if (colon <= 0) return; // curl 的「-H "X;"」= 空的標頭、「-H "X:"」= 拿掉標頭
            var name = h[..colon].Trim();
            var value = h[(colon + 1)..].Trim();
            if (Noise(name))
            {
                noise++;
                return;
            }
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                contentType = value;
                return;
            }
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    step.Auth = "bearer";
                    step.AuthValue = value[7..].Trim();
                    return;
                }
                if (value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var plain = Encoding.UTF8.GetString(Convert.FromBase64String(value[6..].Trim()));
                        int c = plain.IndexOf(':');
                        if (c >= 0)
                        {
                            step.Auth = "basic";
                            step.AuthName = plain[..c];
                            step.AuthValue = plain[(c + 1)..];
                            return;
                        }
                    }
                    catch (FormatException) { }
                }
            }
            step.Headers.Add(new HttpField(name, value));
        }

        while (i < args.Count)
        {
            var a = args[i++];
            string? Next() => i < args.Count ? args[i++] : null;
            if (a.Length < 2 || a[0] != '-')
            {
                if (url == null) url = a;
                else ignored.Add(a);
                continue;
            }
            string opt = a;
            string? val = null;
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = a.IndexOf('=');
                if (eq > 2)
                {
                    opt = a[..eq];
                    val = a[(eq + 1)..];
                }
            }
            else if (a.Length > 2)
            {
                if (ShortWithValue.Contains(a[..2]))
                {
                    opt = a[..2];
                    val = a[2..];
                }
                else if (a.Skip(1).All(c => NoArg.Contains("-" + c) || c is 'G' or 'I' or 'k'))
                {
                    // -sSL、-sG：一串不用值的選項
                    foreach (var c in a.Skip(1))
                        if (c == 'G') get = true;
                        else if (c == 'I') head = true;
                        else if (c == 'k') notes.Add("略過 -k（DesktopPet 一定會檢查 HTTPS 憑證）");
                    continue;
                }
            }

            switch (opt)
            {
                case "-X":
                case "--request":
                    method = val ?? Next();
                    break;
                case "-H":
                case "--header":
                    Header(val ?? Next());
                    break;
                case "-d":
                case "--data":
                case "--data-ascii":
                case "--data-binary":
                case "--data-raw":
                {
                    var d = val ?? Next() ?? "";
                    if (opt != "--data-raw" && d.StartsWith('@')) notes.Add("Body 從檔案讀（" + d + "）不支援，請把內容貼進 Body");
                    else data.Add(d);
                    break;
                }
                case "--data-urlencode":
                    encoded.Add(val ?? Next() ?? "");
                    break;
                case "--json":
                    json = true;
                    data.Add(val ?? Next() ?? "");
                    break;
                case "-u":
                case "--user":
                    user = val ?? Next();
                    break;
                case "-A":
                case "--user-agent":
                    step.Headers.Add(new HttpField("User-Agent", val ?? Next() ?? ""));
                    break;
                case "-e":
                case "--referer":
                    step.Headers.Add(new HttpField("Referer", val ?? Next() ?? ""));
                    break;
                case "-b":
                case "--cookie":
                {
                    var c = val ?? Next() ?? "";
                    if (c.Contains('=')) step.Headers.Add(new HttpField("Cookie", c));
                    else notes.Add("Cookie 從檔案讀不支援");
                    break;
                }
                case "--url":
                    url = val ?? Next();
                    break;
                case "-G":
                case "--get":
                    get = true;
                    break;
                case "-I":
                case "--head":
                    head = true;
                    break;
                case "-m":
                case "--max-time":
                    if (double.TryParse(val ?? Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) && sec > 0)
                        timeout = (int)Math.Ceiling(sec);
                    break;
                case "-k":
                case "--insecure":
                    notes.Add("略過 -k（DesktopPet 一定會檢查 HTTPS 憑證）");
                    break;
                default:
                    if (NoArg.Contains(opt)) break;
                    if (WithArg.Contains(opt))
                    {
                        if (val == null) Next();
                        notes.Add("略過 " + opt);
                        break;
                    }
                    notes.Add("略過不認得的 " + opt);
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            notes.Add("找不到網址");
            return null;
        }
        url = url.Trim();
        if (!url.Contains("://", StringComparison.Ordinal)) url = "http://" + url;
        if (ignored.Count > 0) notes.Add("略過多出來的 " + string.Join(" ", ignored));
        if (noise > 0) notes.Add($"略過瀏覽器自動加的標頭 {noise} 個");

        if (user != null)
        {
            int c = user.IndexOf(':');
            step.Auth = "basic";
            step.AuthName = c >= 0 ? user[..c] : user;
            step.AuthValue = c >= 0 ? user[(c + 1)..] : "";
            if (c < 0) notes.Add("沒有密碼：請自己填");
        }

        var body = string.Join("&", data);
        if (get)
        {
            var query = string.Join("&", data.Concat(encoded.Select(Encode)));
            if (query.Length > 0) url += (url.Contains('?') ? "&" : "?") + query;
        }
        else if (data.Count > 0 || encoded.Count > 0)
        {
            bool isJson = json || (contentType?.Contains("json", StringComparison.OrdinalIgnoreCase) ?? false)
                || (contentType == null && encoded.Count == 0 && LooksLikeJson(body));
            bool isForm = !isJson && (contentType == null || contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase));
            if (isJson)
            {
                step.BodyType = "json";
                step.Body = !body.Contains('\n') && JsonPick.Pretty(body, mask: false) is { } pretty ? pretty : body;
            }
            else if (isForm && FormLines(body, encoded) is { } lines)
            {
                step.BodyType = "form";
                step.Body = string.Join("\n", lines);
            }
            else
            {
                step.BodyType = "text";
                step.Body = body + (encoded.Count > 0 ? (body.Length > 0 ? "&" : "") + string.Join("&", encoded.Select(Encode)) : "");
                step.ContentType = contentType ?? "application/x-www-form-urlencoded";
            }
        }
        else if (contentType != null)
        {
            step.Headers.Add(new HttpField("Content-Type", contentType));
        }

        step.Url = url;
        step.Method = (head ? "HEAD" : method ?? (get ? "GET" : step.BodyType != "none" ? "POST" : "GET")).ToUpperInvariant();
        if (timeout is { } t) step.TimeoutSeconds = t;
        step.Normalize();
        return step;
    }

    private static bool LooksLikeJson(string body)
    {
        var t = body.TrimStart();
        if (t.Length == 0 || (t[0] != '{' && t[0] != '[')) return false;
        try
        {
            using var _ = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>a=1&amp;b=%E4%B8%AD → 「a=1」「b=中」；有一段不是「名稱=值」= null。</summary>
    private static List<string>? FormLines(string body, List<string> encoded)
    {
        var lines = new List<string>();
        if (body.Length > 0)
            foreach (var part in body.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0) return null;
                lines.Add(WebUtility.UrlDecode(part[..eq]) + "=" + WebUtility.UrlDecode(part[(eq + 1)..]));
            }
        foreach (var e in encoded)
        {
            int eq = e.IndexOf('=');
            if (eq <= 0) return null;
            lines.Add(e);
        }
        return lines.Any(l => l.Contains('\n')) ? null : lines;
    }

    /// <summary>--data-urlencode 的「名稱=內容」：內容編碼。</summary>
    private static string Encode(string e)
    {
        int eq = e.IndexOf('=');
        return eq < 0 ? WebUtility.UrlEncode(e) : e[..(eq + 1)] + WebUtility.UrlEncode(e[(eq + 1)..]);
    }

    /// <summary>
    /// 把 curl 指令切成參數：bash（'…'、"…"、$'…'、行尾 \）、Windows cmd（Chrome 的「複製為 cURL (cmd)」：^" 與行尾 ^）、
    /// PowerShell（行尾 `）。
    /// </summary>
    public static List<string> Split(string text)
    {
        if (Regex.IsMatch(text, @"\^""|\^[ \t]*\r?\n"))
        {
            text = Regex.Replace(text, @"\^[ \t]*\r?\n", " ");
            text = Regex.Replace(text, @"\^(.)", "$1", RegexOptions.Singleline);
        }
        text = Regex.Replace(text, @"(\\|`)[ \t]*\r?\n", " ");

        var list = new List<string>();
        var sb = new StringBuilder();
        bool has = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                if (has) list.Add(sb.ToString());
                sb.Clear();
                has = false;
                continue;
            }
            has = true;
            if (c == '\'')
            {
                int j = text.IndexOf('\'', i + 1);
                if (j < 0) j = text.Length;
                sb.Append(text, i + 1, j - i - 1);
                i = j;
                continue;
            }
            if (c == '$' && i + 1 < text.Length && text[i + 1] == '\'')
            {
                for (i += 2; i < text.Length && text[i] != '\''; i++)
                {
                    if (text[i] != '\\' || i + 1 >= text.Length)
                    {
                        sb.Append(text[i]);
                        continue;
                    }
                    char e = text[++i];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'u' when i + 4 < text.Length && int.TryParse(text.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u):
                            sb.Append((char)u);
                            i += 4;
                            break;
                        case 'x' when i + 2 < text.Length && int.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var x):
                            sb.Append((char)x);
                            i += 2;
                            break;
                        default: sb.Append(e); break;
                    }
                }
                continue;
            }
            if (c == '"')
            {
                for (i++; i < text.Length && text[i] != '"'; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\' or '$' or '`') i++;
                    sb.Append(text[i]);
                }
                continue;
            }
            if (c == '\\' && i + 1 < text.Length)
            {
                sb.Append(text[++i]);
                continue;
            }
            sb.Append(c);
        }
        if (has) list.Add(sb.ToString());
        return list;
    }

    /// <summary>
    /// HTTP 步驟 → curl 指令（bash 格式）。參數與金鑰照設定寫（<c>{id}</c>、<c>{secret:名稱}</c>），不會把金鑰的值複製出去。
    /// </summary>
    public static string Format(HttpStep step)
    {
        var sb = new StringBuilder("curl");
        var method = string.IsNullOrWhiteSpace(step.Method) ? "GET" : step.Method.Trim().ToUpperInvariant();
        bool body = step.BodyType != "none";
        if (!(method == "GET" && !body) && !(method == "POST" && body)) sb.Append(" -X ").Append(method);
        sb.Append(' ').Append(Q(step.Url.Trim()));
        void Line(string s) => sb.Append(" \\\n  ").Append(s);
        bool hasType = false;
        foreach (var h in step.Headers.Where(h => !string.IsNullOrWhiteSpace(h.Name)))
        {
            hasType |= h.Name.Trim().Equals("Content-Type", StringComparison.OrdinalIgnoreCase);
            Line("-H " + Q($"{h.Name.Trim()}: {h.Value}"));
        }
        switch (step.Auth)
        {
            case "bearer":
                Line("-H " + Q("Authorization: Bearer " + (step.AuthValue ?? "").Trim()));
                break;
            case "basic":
                Line("-u " + Q((step.AuthName ?? "") + ":" + (step.AuthValue ?? "")));
                break;
            case "header" when !string.IsNullOrWhiteSpace(step.AuthName):
                Line("-H " + Q($"{step.AuthName!.Trim()}: {(step.AuthValue ?? "").Trim()}"));
                break;
        }
        switch (step.BodyType)
        {
            case "json":
                if (!hasType) Line("-H " + Q("Content-Type: application/json"));
                Line("--data-raw " + Q(step.Body));
                break;
            case "form":
                foreach (var l in step.Body.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0))
                    Line("--data-urlencode " + Q(l));
                break;
            case "text":
                if (!hasType) Line("-H " + Q("Content-Type: " + (string.IsNullOrWhiteSpace(step.ContentType) ? "text/plain; charset=utf-8" : step.ContentType!.Trim())));
                Line("--data-raw " + Q(step.Body));
                break;
        }
        if (step.TimeoutSeconds != 30) Line("--max-time " + step.TimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";
}

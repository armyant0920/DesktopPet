using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>收到的一個請求。</summary>
public sealed record SignalRequest(string Method, string Path, string Query, string? Origin, string Body);

/// <summary>要回覆的內容（JSON）。</summary>
public sealed record SignalResponse(int Status, string Json)
{
    public static SignalResponse Ok(string json = "{\"ok\":true}") => new(200, json);
    public static SignalResponse Error(int status, string message)
        => new(status, "{\"ok\":false,\"error\":" + System.Text.Json.JsonSerializer.Serialize(message) + "}");
}

/// <summary>
/// 只在本機（127.0.0.1）聽的小小 HTTP 伺服器：讓 Claude Code 的 hook、瀏覽器擴充功能、其他程式回報工作狀態。
/// <para>安全：</para>
/// <list type="bullet">
/// <item>只綁 127.0.0.1，其他電腦連不到。</item>
/// <item>Host 必須是 127.0.0.1 或 localhost（擋 DNS rebinding）。</item>
/// <item>有 Origin 的請求只接受瀏覽器擴充功能（chrome-extension://、moz-extension://）：
///   一般網頁裡的程式碼不能假冒回報。命令列程式（curl、我們自己的 signal）不帶 Origin。</item>
/// <item>只收狀態回報，<b>不會</b>因為收到請求而執行任何指令。</item>
/// </list>
/// 處理函式在背景執行緒上呼叫（要自己切回 UI 執行緒）。
/// </summary>
public sealed class SignalServer : IDisposable
{
    public const int DefaultPort = 47213;
    private const int MaxHeader = 16 * 1024;
    private const int MaxBody = 256 * 1024;

    private readonly Func<SignalRequest, SignalResponse> _handler;
    private TcpListener? _listener;
    private Thread? _thread;
    private volatile bool _stopping;

    public SignalServer(int port, Func<SignalRequest, SignalResponse> handler)
    {
        Port = port;
        _handler = handler;
    }

    /// <summary>實際在聽的連接埠（建構時給 0 = 系統隨便挑一個，給測試用）。</summary>
    public int Port { get; private set; }
    public bool Running => _listener != null && !_stopping;

    /// <summary>開始聽；連接埠被佔用時丟出 <see cref="SocketException"/>。</summary>
    public void Start()
    {
        if (_listener != null) return;
        var l = new TcpListener(IPAddress.Loopback, Port);
        l.Server.ExclusiveAddressUse = true;
        l.Start(32);
        _listener = l;
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "DesktopPet.Signal" };
        _thread.Start();
    }

    public void Dispose()
    {
        _stopping = true;
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private void AcceptLoop()
    {
        while (!_stopping)
        {
            TcpClient client;
            try { client = _listener!.AcceptTcpClient(); }
            catch { if (_stopping) return; Thread.Sleep(50); continue; }
            ThreadPool.QueueUserWorkItem(_ => Serve(client));
        }
    }

    private void Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                var stream = client.GetStream();
                var (resp, origin) = Handle(stream);
                Write(stream, resp, origin);
            }
            catch { /* 連線中斷之類的，忽略 */ }
        }
    }

    private (SignalResponse Resp, string? Origin) Handle(NetworkStream stream)
    {
        // 讀到標頭結束（\r\n\r\n）
        var buf = new List<byte>(1024);
        var one = new byte[1];
        while (true)
        {
            if (stream.Read(one, 0, 1) <= 0) return (SignalResponse.Error(400, "連線中斷"), null);
            buf.Add(one[0]);
            int n = buf.Count;
            if (n >= 4 && buf[n - 4] == '\r' && buf[n - 3] == '\n' && buf[n - 2] == '\r' && buf[n - 1] == '\n') break;
            if (n > MaxHeader) return (SignalResponse.Error(431, "標頭太大"), null);
        }
        var head = Encoding.ASCII.GetString(buf.ToArray()).Split("\r\n");
        var first = head[0].Split(' ');
        if (first.Length < 2) return (SignalResponse.Error(400, "看不懂的請求"), null);
        var method = first[0].ToUpperInvariant();
        var target = first[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in head.Skip(1))
        {
            int c = line.IndexOf(':');
            if (c > 0) headers[line[..c].Trim()] = line[(c + 1)..].Trim();
        }
        headers.TryGetValue("Origin", out var origin);

        if (!headers.TryGetValue("Host", out var host) || !AllowedHost(host, Port))
            return (SignalResponse.Error(403, "Host 不對"), null);
        if (!AllowedOrigin(origin))
            return (SignalResponse.Error(403, "只接受本機程式或瀏覽器擴充功能"), null);
        if (method == "OPTIONS") return (new SignalResponse(204, ""), origin);
        if (headers.ContainsKey("Transfer-Encoding")) return (SignalResponse.Error(411, "請附上 Content-Length"), origin);

        string body = "";
        if (headers.TryGetValue("Content-Length", out var cl))
        {
            if (!int.TryParse(cl, out var len) || len < 0 || len > MaxBody) return (SignalResponse.Error(413, "內容太大"), origin);
            var data = new byte[len];
            int read = 0;
            while (read < len)
            {
                int r = stream.Read(data, read, len - read);
                if (r <= 0) break;
                read += r;
            }
            body = Encoding.UTF8.GetString(data, 0, read);
        }

        int q = target.IndexOf('?');
        var path = q >= 0 ? target[..q] : target;
        var query = q >= 0 ? target[(q + 1)..] : "";
        try { return (_handler(new SignalRequest(method, path, query, origin, body)), origin); }
        catch (Exception ex) { return (SignalResponse.Error(500, ex.Message), origin); }
    }

    private static void Write(NetworkStream stream, SignalResponse r, string? origin)
    {
        var body = Encoding.UTF8.GetBytes(r.Json);
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(r.Status).Append(' ').Append(Reason(r.Status)).Append("\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\nConnection: close\r\n");
        if (origin != null && AllowedOrigin(origin))
        {
            sb.Append("Access-Control-Allow-Origin: ").Append(origin).Append("\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST\r\nAccess-Control-Allow-Headers: Content-Type\r\n");
        }
        sb.Append("\r\n");
        var headBytes = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(headBytes, 0, headBytes.Length);
        stream.Write(body, 0, body.Length);
        stream.Flush();
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 204 => "No Content", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
        411 => "Length Required", 413 => "Payload Too Large", 431 => "Request Header Fields Too Large", _ => "Error",
    };

    /// <summary>Host 標頭必須指向本機的這個連接埠。</summary>
    public static bool AllowedHost(string? host, int port)
        => host != null && (host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
            || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase));

    /// <summary>沒有 Origin（命令列程式）或來自瀏覽器擴充功能才接受。</summary>
    public static bool AllowedOrigin(string? origin)
        => origin == null
            || origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
            || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)
            || origin.StartsWith("safari-web-extension://", StringComparison.OrdinalIgnoreCase);
}

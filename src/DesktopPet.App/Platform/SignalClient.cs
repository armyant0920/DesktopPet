using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using DesktopPet.Core.Features.Jobs;
using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>
/// <c>DesktopPet.exe signal …</c>：不開視窗、不佔用單一執行個體，把一則工作回報送給正在執行的 DesktopPet 就結束。
/// <list type="bullet">
/// <item><c>signal claude-code</c>：Claude Code 的 hook（從標準輸入讀 hook 的 JSON）。
///   在這個行程裡就整理成幾個欄位（<see cref="SignalPayloads.ToRelay"/>），工具的輸入、對話內容不會整包送出去。</item>
/// <item><c>signal --job build --state done --text "成功"</c>：任何程式、腳本的回報。</item>
/// </list>
/// DesktopPet 沒在執行、或回報關掉時什麼都不做。永遠回傳 0、不輸出任何東西（不影響 Claude Code）。
/// </summary>
internal static class SignalClient
{
    private const int MaxInput = 8 * 1024 * 1024;

    public static int Run(string[] args)
    {
        try
        {
            var settings = AppSettings.Load();
            if (!settings.Jobs.Enabled) return 0;
            int port = settings.Jobs.Port;
            if (args.Length >= 2 && args[1] == "claude-code")
            {
                var text = ReadInput(TimeSpan.FromSeconds(5));
                if (text == null || JsonNode.Parse(text) is not JsonObject hook) return 0;
                // 剛送出提示的那一刻，前景視窗就是你打字的終端機；其他時候從上層行程找
                long window = ClaudeHooks.Str(hook["hook_event_name"]) == "UserPromptSubmit"
                    ? GetForegroundWindow().ToInt64()
                    : HostWindow();
                if (ClaudeHooks.ToSignal(hook, window) is not { } signal) return 0;
                Post(port, "/v1/relay", SignalPayloads.ToRelay(signal).ToJsonString());
            }
            else if (Generic(args.Skip(1).ToArray()) is { } body)
                Post(port, "/v1/signal", body.ToJsonString());
        }
        catch (Exception ex)
        {
            try { Log.Warn("signal：" + ex.Message); } catch { }
        }
        return 0;
    }

    /// <summary>--job build --state done --title 建置 --text 成功 --detail … --progress 0.5 --group 專案 --ended</summary>
    private static JsonObject? Generic(string[] args)
    {
        var o = new JsonObject();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) continue;
            var name = a[2..];
            if (name == "ended")
            {
                o["ended"] = true;
                continue;
            }
            if (i + 1 >= args.Length) break;
            var value = args[++i];
            switch (name)
            {
                case "job" or "state" or "title" or "text" or "detail" or "group":
                    o[name] = value;
                    break;
                case "progress" when double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p):
                    o["progress"] = p > 1 ? p / 100 : p;
                    break;
            }
        }
        return o["job"] == null ? null : o;
    }

    private static string? ReadInput(TimeSpan timeout)
    {
        using var stdin = Console.OpenStandardInput();
        var task = Task.Run(() =>
        {
            using var ms = new MemoryStream();
            var buf = new byte[64 * 1024];
            int n;
            while ((n = stdin.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + n > MaxInput) return null; // 太大（例如寫入很大的檔案）：不處理
                ms.Write(buf, 0, n);
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        });
        return task.Wait(timeout) ? task.Result : null;
    }

    /// <summary>往上找啟動我們的行程（Claude Code → 殼層 → 終端機／VS Code），第一個有主視窗的就是。</summary>
    private static long HostWindow()
    {
        try
        {
            var parents = ProcessParents();
            int pid = Environment.ProcessId;
            for (int i = 0; i < 12; i++)
            {
                if (!parents.TryGetValue(pid, out var me)) break;
                pid = me.Parent;
                if (pid <= 4 || !parents.TryGetValue(pid, out var up)) break;
                if (up.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) break;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    var h = p.MainWindowHandle;
                    if (h != IntPtr.Zero) return h.ToInt64();
                }
                catch { /* 行程已經結束 */ }
            }
        }
        catch { }
        return 0;
    }

    private static Dictionary<int, (int Parent, string Exe)> ProcessParents()
    {
        var map = new Dictionary<int, (int, string)>();
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return map;
            do map[(int)e.th32ProcessID] = ((int)e.th32ParentProcessID, e.szExeFile ?? "");
            while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    /// <summary>直接用 TCP 送一個 HTTP 請求（比 HttpClient 啟動快，也不會經過系統的 proxy 設定）。</summary>
    private static void Post(int port, string path, string json)
    {
        using var client = new TcpClient();
        try
        {
            if (!client.ConnectAsync("127.0.0.1", port).Wait(TimeSpan.FromSeconds(1))) return;
        }
        catch { return; } // DesktopPet 沒在執行
        client.SendTimeout = client.ReceiveTimeout = 2000;
        var body = Encoding.UTF8.GetBytes(json);
        var head = Encoding.ASCII.GetBytes(
            $"POST {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        var stream = client.GetStream();
        stream.Write(head);
        stream.Write(body);
        stream.Flush();
        var buf = new byte[256];
        try { _ = stream.Read(buf, 0, buf.Length); } catch { } // 等 App 收完再關（回覆內容不重要）
    }
}

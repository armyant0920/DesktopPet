using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopPet.Core.Features.Jobs;

/// <summary>
/// 本機回報伺服器（<see cref="SignalServer"/>）的路由：把請求轉成 <see cref="JobSignal"/> 交給 App。
/// <list type="table">
/// <item><term>GET /v1/ping</term><description>確認 DesktopPet 在執行（擴充功能的設定頁用）。</description></item>
/// <item><term>POST /v1/relay</term><description><c>DesktopPet.exe signal …</c> 轉送的回報（只接受本機程式，不接受瀏覽器）。</description></item>
/// <item><term>POST /v1/signal</term><description>任何程式的回報：<c>{"job":"build","state":"done","text":"成功"}</c>。</description></item>
/// <item><term>POST /v1/web</term><description>瀏覽器擴充功能（claude.ai 對話）的回報。</description></item>
/// <item><term>GET /v1/web/commands</term><description>擴充功能來拿「切到這個分頁」的要求（也包括盯哨的工作），以及「暫停這個盯哨」：<c>{"focus":[…],"pause":["watch:el-3"]}</c>。</description></item>
/// <item><term>POST /v1/watch</term><description>擴充功能的盯哨：網頁上盯著的東西變了。你在 DesktopPet 按了「暫停盯哨」而擴充功能還沒拿走的話，這則回報不算，回覆 <c>{"pause":true}</c>。</description></item>
/// <item><term>GET /v1/pets</term><description>畫面上有哪幾種寵物（擴充功能讓你挑盯哨交給誰）：<c>{"pets":[{"id":"mochi","name":"麻糬"}]}</c>。</description></item>
/// </list>
/// 處理函式在伺服器的背景執行緒上呼叫；<c>apply</c> 要自己切回 UI 執行緒。
/// 這裡只收狀態回報，不會執行任何指令。
/// </summary>
public sealed class JobRouter
{
    private readonly Action<JobSignal> _apply;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _focus = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pause = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<PetChoice> _pets = Array.Empty<PetChoice>();

    public JobRouter(Action<JobSignal> apply) => _apply = apply;

    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    /// <summary>「切到這個分頁」的要求多久沒被擴充功能拿走就作廢。</summary>
    public TimeSpan FocusTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>請擴充功能把某個 claude.ai 對話的分頁切到前面（UI 執行緒呼叫）。</summary>
    public void RequestWebFocus(string jobKey)
    {
        lock (_gate) _focus[jobKey] = Clock();
    }

    /// <summary>
    /// 請擴充功能暫停一個盯哨（UI 執行緒呼叫；<paramref name="jobKey"/> 是 <c>watch:…</c>）。
    /// 擴充功能下一次來拿指令或回報時交給它、只交一次；在那之前這個盯哨的回報一律不算，不會再叫你。
    /// 不會過期：擴充功能可能很久之後才再回報（定時盯哨每 N 分鐘）。
    /// </summary>
    public void PauseWatch(string jobKey)
    {
        if (!jobKey.StartsWith("watch:", StringComparison.Ordinal)) return;
        lock (_gate) _pause.Add(jobKey);
    }

    /// <summary>更新畫面上的寵物（任何執行緒都可以呼叫；同一種只列一次）。</summary>
    public void SetPets(IEnumerable<PetChoice> pets)
        => _pets = pets.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    public IReadOnlyList<PetChoice> Pets => _pets;

    public SignalResponse Handle(SignalRequest r)
    {
        switch (r.Method, r.Path)
        {
            case ("GET", "/v1/ping"):
                return SignalResponse.Ok("{\"ok\":true,\"app\":\"DesktopPet\",\"api\":1}");

            case ("POST", "/v1/relay"):
            {
                if (r.Origin != null) return SignalResponse.Error(403, "只接受本機程式");
                if (Parse(r.Body) is not { } o) return SignalResponse.Error(400, "內容要是 JSON 物件");
                if (SignalPayloads.FromRelay(o) is not { } s) return SignalResponse.Error(400, "缺少 key 或 kind");
                _apply(s);
                return SignalResponse.Ok();
            }

            case ("POST", "/v1/signal"):
            {
                if (Parse(r.Body) is not { } o) return SignalResponse.Error(400, "內容要是 JSON 物件");
                if (SignalPayloads.Generic(o) is not { } s) return SignalResponse.Error(400, "缺少 job（工作的名字）");
                _apply(s);
                return SignalResponse.Ok();
            }

            case ("POST", "/v1/web"):
            {
                if (Parse(r.Body) is not { } o) return SignalResponse.Error(400, "內容要是 JSON 物件");
                if (SignalPayloads.Web(o) is not { } s) return SignalResponse.Error(400, "缺少 conversation 或 tab");
                _apply(s);
                bool focus = TakeFocus(s.Key);
                return SignalResponse.Ok(focus ? "{\"ok\":true,\"focus\":true}" : "{\"ok\":true}");
            }

            case ("POST", "/v1/watch"):
            {
                if (Parse(r.Body) is not { } o) return SignalResponse.Error(400, "內容要是 JSON 物件");
                if (SignalPayloads.Watch(o) is not { } s) return SignalResponse.Error(400, "缺少 watch（盯哨的編號）");
                // 你已經按了暫停：這則不算，請擴充功能把它暫停
                if (TakePause(s.Key)) return SignalResponse.Ok("{\"ok\":true,\"pause\":true}");
                _apply(s);
                return SignalResponse.Ok();
            }

            case ("GET", "/v1/pets"):
            {
                var list = new JsonArray();
                foreach (var p in _pets) list.Add(new JsonObject { ["id"] = p.Id, ["name"] = p.Name });
                return SignalResponse.Ok(new JsonObject { ["ok"] = true, ["pets"] = list }.ToJsonString());
            }

            case ("GET", "/v1/web/commands"):
            {
                var keys = TakeAllFocus();
                var pause = TakeAllPause();
                return SignalResponse.Ok("{\"ok\":true,\"focus\":" + JsonSerializer.Serialize(keys) + ",\"pause\":" + JsonSerializer.Serialize(pause) + "}");
            }

            case ("GET", _) or ("POST", _):
                return SignalResponse.Error(404, "沒有這個路徑：" + r.Path);
            default:
                return SignalResponse.Error(405, "只接受 GET、POST");
        }
    }

    private bool TakeFocus(string key)
    {
        lock (_gate)
        {
            Expire();
            return _focus.Remove(key);
        }
    }

    private List<string> TakeAllFocus()
    {
        lock (_gate)
        {
            Expire();
            var keys = _focus.Keys.ToList();
            _focus.Clear();
            return keys;
        }
    }

    private bool TakePause(string key)
    {
        lock (_gate) return _pause.Remove(key);
    }

    private List<string> TakeAllPause()
    {
        lock (_gate)
        {
            var keys = _pause.ToList();
            _pause.Clear();
            return keys;
        }
    }

    private void Expire()
    {
        var now = Clock();
        foreach (var k in _focus.Where(kv => now - kv.Value > FocusTimeout).Select(kv => kv.Key).ToList()) _focus.Remove(k);
    }

    private static JsonObject? Parse(string body)
    {
        try { return JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { return null; }
    }
}

/// <summary>可以指定負責盯哨的寵物（品種 id 與名稱）。</summary>
public sealed record PetChoice(string Id, string Name);

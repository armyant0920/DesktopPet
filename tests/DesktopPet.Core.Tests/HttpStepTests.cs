using System.Text;
using System.Text.Json;
using DesktopPet.Core.Features.Flows;
using DesktopPet.Core.Features.Jobs;
using Xunit;

namespace DesktopPet.Core.Tests;

/// <summary>HTTP 請求步驟：組出 API 呼叫、參數只是資料、取值給下一步、curl 互轉。</summary>
public class HttpStepTests
{
    private static Dictionary<string, string> V(params (string, string)[] kv)
    {
        var d = FlowVars.New();
        foreach (var (k, v) in kv) d[k] = v;
        return d;
    }

    private static string? Secret(string name) => name == "erp" ? "eyJhbGciOi.secret.sig" : null;

    private static HttpCall Build(HttpStep s, Dictionary<string, string>? vars = null)
    {
        var call = HttpTemplate.Build(s, vars ?? V(), Secret, out var problem);
        Assert.True(call != null, problem);
        return call!;
    }

    private static string? Problem(HttpStep s, Dictionary<string, string>? vars = null)
    {
        Assert.Null(HttpTemplate.Build(s, vars ?? V(), Secret, out var problem));
        return problem;
    }

    private static string BodyText(HttpCall c) => Encoding.UTF8.GetString(c.Body!);

    // ───────── 組出請求 ─────────

    [Fact]
    public void AJsonPostWithAJwtIsBuiltAsWritten()
    {
        var s = new HttpStep
        {
            Method = "post",
            Url = "https://erp.local/api/v1/orders?folder={folder}",
            Headers = { new("X-Team", "會計"), new("Accept", "application/json") },
            Auth = "bearer",
            AuthValue = "{secret:erp}",
            BodyType = "json",
            Body = "{\"name\": \"{flow}\", \"run\": {run}, \"tags\": [\"a\"]}",
        };
        var c = Build(s, V(("folder", @"D:\出貨\A 001"), ("flow", "每日出貨"), ("run", "3")));
        Assert.Equal("POST", c.Method);
        Assert.Equal("https://erp.local/api/v1/orders?folder=D%3A%5C%E5%87%BA%E8%B2%A8%5CA%20001", c.Url.AbsoluteUri);
        Assert.Contains(new KeyValuePair<string, string>("Authorization", "Bearer eyJhbGciOi.secret.sig"), c.Headers);
        Assert.Contains(new KeyValuePair<string, string>("X-Team", "會計"), c.Headers);
        Assert.Equal("application/json; charset=utf-8", c.ContentType);
        using var doc = JsonDocument.Parse(BodyText(c));
        Assert.Equal("每日出貨", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("run").GetInt32());
        // 金鑰不會出現在給人看的地方
        Assert.DoesNotContain("secret.sig", c.Display);
        Assert.Contains("eyJhbGciOi.secret.sig", c.Secrets);
    }

    [Fact]
    public void BearerAcceptsAPastedBearerPrefixAndOtherAuthKinds()
    {
        var c = Build(new HttpStep { Url = "https://x/", Auth = "bearer", AuthValue = "Bearer abc.def" });
        Assert.Contains(new KeyValuePair<string, string>("Authorization", "Bearer abc.def"), c.Headers);

        c = Build(new HttpStep { Url = "https://x/", Auth = "basic", AuthName = "pet", AuthValue = "p@ss:中" });
        Assert.Contains(new KeyValuePair<string, string>("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("pet:p@ss:中"))), c.Headers);

        c = Build(new HttpStep { Url = "https://x/", Auth = "header", AuthName = "X-Api-Key", AuthValue = "{secret:erp}" });
        Assert.Contains(new KeyValuePair<string, string>("X-Api-Key", "eyJhbGciOi.secret.sig"), c.Headers);

        Assert.Contains("金鑰「nope」", Problem(new HttpStep { Url = "https://x/", Auth = "bearer", AuthValue = "{secret:nope}" }));
        Assert.Contains("空的", Problem(new HttpStep { Url = "https://x/", Auth = "bearer", AuthValue = " " }));
    }

    [Fact]
    public void FormAndTextBodies()
    {
        var c = Build(new HttpStep
        {
            Method = "POST", Url = "https://x/login", BodyType = "form",
            Body = "user=pet\r\npassword={secret:erp}\n\nnote={msg}",
        }, V(("msg", "a&b=c 中")));
        Assert.Equal("application/x-www-form-urlencoded", c.ContentType);
        Assert.Equal("user=pet&password=eyJhbGciOi.secret.sig&note=a%26b%3Dc+%E4%B8%AD", BodyText(c));

        c = Build(new HttpStep { Method = "POST", Url = "https://x/", BodyType = "text", Body = "hello {msg}", ContentType = "text/csv" }, V(("msg", "世界")));
        Assert.Equal("text/csv", c.ContentType);
        Assert.Equal("hello 世界", BodyText(c));

        // 標頭寫了 Content-Type 就用它
        c = Build(new HttpStep { Method = "POST", Url = "https://x/", BodyType = "json", Body = "{}", Headers = { new("Content-Type", "application/vnd.api+json") } });
        Assert.Equal("application/vnd.api+json", c.ContentType);
        Assert.DoesNotContain(c.Headers, h => h.Key == "Content-Type");

        Assert.Contains("第 2 行", Problem(new HttpStep { Url = "https://x/", BodyType = "form", Body = "a=1\nb" }));
    }

    // ───────── 參數只是資料 ─────────

    [Fact]
    public void ValuesCannotChangeWhereTheRequestGoes()
    {
        Assert.Contains("主機", Problem(new HttpStep { Url = "https://{host}/api" }, V(("host", "evil.example"))));
        Assert.Contains("主機", Problem(new HttpStep { Url = "https://erp.local{x}/api" }, V(("x", ".evil.example"))));
        Assert.Contains("http://", Problem(new HttpStep { Url = "{url}" }, V(("url", "https://evil.example/"))));
        Assert.Contains("http://", Problem(new HttpStep { Url = "file:///C:/x" }));

        // 路徑、查詢字串裡的值：/、?、&、# 都被編碼，跳不出原本的位置
        var c = Build(new HttpStep { Url = "https://erp.local/files/{file}?q={q}" }, V(("file", "../../admin?x=1#"), ("q", "a&admin=true")));
        Assert.Equal("erp.local", c.Url.Host);
        Assert.Equal("/files/..%2F..%2Fadmin%3Fx%3D1%23", c.Url.AbsolutePath);
        Assert.Equal("?q=a%26admin%3Dtrue", c.Url.Query);
    }

    [Fact]
    public void ValuesCannotAddHeaders()
    {
        var bad = V(("v", "x\r\nX-Admin: 1"));
        Assert.Contains("換行", Problem(new HttpStep { Url = "https://x/", Headers = { new("X-Note", "{v}") } }, bad));
        Assert.Contains("換行", Problem(new HttpStep { Url = "https://x/", Auth = "bearer", AuthValue = "{v}" }, bad));
        Assert.Contains("名稱", Problem(new HttpStep { Url = "https://x/", Headers = { new("X Bad", "1") } }));
    }

    [Fact]
    public void ValuesCannotAddJsonFields()
    {
        var s = new HttpStep
        {
            Method = "POST", Url = "https://x/", BodyType = "json",
            Body = "{\"name\": \"{name}\", \"count\": {count}, \"note\": {note}, \"items\": {items}}",
        };
        var c = Build(s, V(("name", "a\", \"admin\": true, \"x\": \"\\"), ("count", "5"), ("note", "1, \"admin\": true"), ("items", "[1, 2]")));
        using var doc = JsonDocument.Parse(BodyText(c));
        var root = doc.RootElement;
        Assert.False(root.TryGetProperty("admin", out _));
        Assert.Equal("a\", \"admin\": true, \"x\": \"\\", root.GetProperty("name").GetString()); // 原樣變成字串的內容
        Assert.Equal(5, root.GetProperty("count").GetInt32());                                  // 完整的 JSON 值原樣放
        Assert.Equal("1, \"admin\": true", root.GetProperty("note").GetString());              // 不是完整的值 → 字串
        Assert.Equal(2, root.GetProperty("items").GetArrayLength());

        Assert.Contains("JSON", Problem(new HttpStep { Url = "https://x/", BodyType = "json", Body = "{\"a\": }" }));
    }

    [Fact]
    public void MissingValuesAreNotSentAsTheyAre()
    {
        var p = Problem(new HttpStep { Url = "https://x/orders/{order_id}" });
        Assert.Contains("{order_id}", p);
        Assert.Contains("沒有值", p);
        // 設定檢查不需要真的值（每個參數都當作有值）
        Assert.Empty(HttpTemplate.Check(new HttpStep { Url = "https://x/orders/{order_id}", BodyType = "json", Body = "{\"a\": {n}}" }));
        Assert.NotEmpty(HttpTemplate.Check(new HttpStep { Url = "" }));
        Assert.NotEmpty(HttpTemplate.Check(new HttpStep { Url = "https://x/", Extract = { new("run", "id") } }));     // 內建的名稱
        Assert.NotEmpty(HttpTemplate.Check(new HttpStep { Url = "https://x/", Extract = { new("a-b", "id") } }));     // 名稱不能有 -
        Assert.Equal(new[] { "order_id", "n" }, HttpTemplate.VarNames(new HttpStep { Url = "https://x/{order_id}", BodyType = "json", Body = "{n}" }));
        Assert.Equal(new[] { "erp" }, HttpTemplate.SecretNames(new HttpStep { Url = "https://x/", Auth = "bearer", AuthValue = "{secret:erp}" }));
    }

    // ───────── 取值 ─────────

    [Fact]
    public void ValuesArePickedFromTheResponse()
    {
        const string body = "{\"data\": {\"items\": [{\"id\": 42, \"name\": \"甲\"}], \"ok\": true, \"none\": null, \"a.b\": \"dot\"}, \"Token\": \"t\"}";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Location"] = "/jobs/9" };
        string Pick(string path) => JsonPick.TryPick(body, headers, path, out var v) ? v : "<沒有>";
        Assert.Equal("42", Pick("data.items[0].id"));
        Assert.Equal("甲", Pick("$.data.items[0].name"));
        Assert.Equal("true", Pick("data.ok"));
        Assert.Equal("", Pick("data.none"));
        Assert.Equal("dot", Pick("data[\"a.b\"]"));
        Assert.Equal("t", Pick("token")); // 大小寫不一定
        Assert.Equal("{\"id\": 42, \"name\": \"甲\"}", Pick("data.items[0]"));
        Assert.Equal("/jobs/9", Pick("header:location"));
        Assert.Equal(body, Pick("$"));
        Assert.Equal("<沒有>", Pick("data.items[1].id"));
        Assert.Equal("<沒有>", Pick("data.missing"));
        Assert.False(JsonPick.TryPick("not json", null, "a", out _));
    }

    [Fact]
    public void PreviewsHideSecretLookingFields()
    {
        var lines = HttpRunner.Preview("{\"access_token\": \"eyJabc\", \"user\": \"pet\", \"password\": \"x\"}", 12);
        var text = string.Join("\n", lines);
        Assert.DoesNotContain("eyJabc", text);
        Assert.Contains("pet", text);
        Assert.Equal("（不顯示）", FlowVars.Show("jwt", "eyJ"));
        Assert.Equal("123", FlowVars.Show("order_id", "123"));
    }

    // ───────── 在流程裡執行 ─────────

    /// <summary>假的 API：照網址回應，記下送出的請求。</summary>
    private sealed class FakeApi
    {
        public readonly List<HttpCall> Calls = new();
        public Func<HttpCall, HttpReply> Reply = _ => new HttpReply(200, "OK", "{}", new Dictionary<string, string>(), TimeSpan.FromMilliseconds(5));

        public Task<HttpReply> Send(HttpCall call, TimeSpan timeout, CancellationToken ct)
        {
            lock (Calls) Calls.Add(call);
            return Task.FromResult(Reply(call));
        }
    }

    private static HttpReply Json(string body, int status = 200) => new(status, status == 200 ? "OK" : "Error", body, new Dictionary<string, string>(), TimeSpan.FromMilliseconds(30));

    [Fact]
    public async Task LoginThenUseTheTokenInTheNextSteps()
    {
        var api = new FakeApi
        {
            Reply = c => c.Url.AbsolutePath switch
            {
                "/auth/login" => Json("{\"access_token\": \"jwt-123456\", \"user\": {\"id\": 7}}"),
                "/orders" => Json("{\"id\": \"A001\", \"status\": \"queued\"}"),
                _ => Json("{}", 404),
            },
        };
        var f = new FlowDefinition
        {
            Name = "下單",
            Steps =
            {
                new FlowStep
                {
                    Name = "登入",
                    Http = new HttpStep
                    {
                        Method = "POST", Url = "https://erp.local/auth/login", BodyType = "json",
                        Body = "{\"user\": \"pet\", \"password\": \"{secret:erp}\"}",
                        Extract = { new("token", "access_token"), new("uid", "user.id") },
                    },
                },
                new FlowStep
                {
                    Name = "下單",
                    Http = new HttpStep
                    {
                        Method = "POST", Url = "https://erp.local/orders", Auth = "bearer", AuthValue = "{token}",
                        BodyType = "json", Body = "{\"by\": {uid}}", Extract = { new("order", "id") },
                    },
                },
                new FlowStep { Name = "通知", Command = "notify.bat {order}" },
            },
        };
        var commands = new List<(string Command, IReadOnlyDictionary<string, string?> Env)>();
        Task<CommandResult> Run(string command, string? folder, CommandOptions o, CancellationToken ct)
        {
            commands.Add((command, o.Environment!));
            return Task.FromResult(new CommandResult { ExitCode = 0, LastLine = "ok" });
        }
        var r = await FlowRunner.RunAsync(f, FlowVars.Start(f, new FlowState(), "manual", DateTime.Now),
            new FlowRunOptions { Run = Run, Send = api.Send, Secret = Secret });

        Assert.Equal(FlowStatus.Ok, r.Status);
        Assert.Equal(2, api.Calls.Count);
        Assert.Contains(new KeyValuePair<string, string>("Authorization", "Bearer jwt-123456"), api.Calls[1].Headers);
        Assert.Equal("{\"by\": 7}", BodyText(api.Calls[1]));
        Assert.Equal("notify.bat A001", commands.Single().Command);
        Assert.Equal("jwt-123456", commands.Single().Env["PET_TOKEN"]); // 腳本也拿得到

        // 小卡、紀錄看不到金鑰和 Token
        var detail = FlowRunner.Detail(f, r, "manual", DateTime.Now);
        Assert.DoesNotContain("jwt-123456", detail);
        Assert.DoesNotContain("secret.sig", detail);
        Assert.Contains("{order}=A001", detail);
        Assert.Contains("> POST https://erp.local/orders", detail);
    }

    [Fact]
    public async Task FailuresStopTheFlowAndSayWhy()
    {
        var api = new FakeApi { Reply = _ => Json("{\"error\": \"沒有權限\"}", 403) };
        var f = new FlowDefinition
        {
            Name = "x",
            Steps =
            {
                new FlowStep { Http = new HttpStep { Url = "https://erp.local/a" } },
                new FlowStep { Http = new HttpStep { Url = "https://erp.local/b" } },
            },
        };
        var r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = api.Send });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Single(api.Calls);
        Assert.Equal(403, r.Steps[0].Result!.ExitCode);
        Assert.Contains("HTTP 403", r.Summary);
        Assert.Contains("沒有權限", r.Steps[0].Result!.Tail); // 錯誤的內容看得到

        // 取不到值也是失敗
        api.Reply = _ => Json("{\"data\": {}}");
        f.Steps[0].Http!.Extract.Add(new("id", "data.id"));
        r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = api.Send });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Contains("data.id", r.Summary);

        // 設定有問題（沒有值的參數）：不送出
        api.Calls.Clear();
        f.Steps[0].Http!.Url = "https://erp.local/{nope}";
        r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = api.Send });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Empty(api.Calls);
        Assert.Contains("{nope}", r.Steps[0].NotRun);

        // 連不上
        f.Steps[0].Http!.Url = "https://erp.local/a";
        r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = (_, _, _) => throw new HttpRequestException("No such host") });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Contains("連不上 erp.local", r.Summary);
    }

    [Fact]
    public async Task RetriesUntilTheJobIsDone()
    {
        int n = 0;
        var api = new FakeApi { Reply = _ => ++n < 3 ? Json("{\"status\": \"running\"}") : Json("{\"status\": \"done\", \"url\": \"https://x/r.pdf\"}") };
        var lines = new List<string>();
        var f = new FlowDefinition
        {
            Name = "等報表",
            Steps =
            {
                new FlowStep
                {
                    Http = new HttpStep
                    {
                        Url = "https://erp.local/jobs/1", Expect = "\"done\"", Retries = 5, RetrySeconds = 1,
                        Extract = { new("report", "url") },
                    },
                },
            },
        };
        var r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = api.Send, OnLine = lines.Add });
        Assert.Equal(FlowStatus.Ok, r.Status);
        Assert.Equal(3, api.Calls.Count);
        Assert.Equal("https://x/r.pdf", r.Vars["report"]);
        Assert.Equal(2, lines.Count(l => l.Contains("再試")));

        // 次數用完還沒好 = 失敗
        n = -100;
        f.Steps[0].Http!.Retries = 1;
        r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = api.Send });
        Assert.Equal(FlowStatus.Failed, r.Status);
        Assert.Contains("還沒有", r.Summary);
    }

    [Fact]
    public async Task StoppingWhileWaitingToRetryStopsTheFlow()
    {
        var api = new FakeApi { Reply = _ => Json("{}", 503) };
        var f = new FlowDefinition { Name = "x", Steps = { new FlowStep { Http = new HttpStep { Url = "https://x/", Retries = 10, RetrySeconds = 60 } } } };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var r = await FlowRunner.RunAsync(f, FlowVars.New(), new FlowRunOptions { Send = api.Send }, cts.Token);
        Assert.Equal(FlowStatus.Cancelled, r.Status);
    }

    [Fact]
    public void HttpStepsAreSavedAndCheckedWithTheFlow()
    {
        var f = new FlowDefinition
        {
            Name = "API",
            Steps = { new FlowStep { Http = new HttpStep { Method = "post", Url = "https://x/{id}", Retries = 99999 } } },
        };
        var back = FlowStore.Parse(FlowStore.Serialize(new[] { f })).Single();
        var h = back.Steps[0].Http!;
        Assert.Equal("POST", h.Method);
        Assert.Equal(1000, h.Retries);
        Assert.Empty(FlowStore.Problems(back));
        Assert.Equal("POST https://x/{id}", back.Steps[0].Describe());
        back.Steps[0].Http!.Url = "ftp://x";
        Assert.Contains(FlowStore.Problems(back), p => p.Contains("http://"));
        // 指令步驟照舊
        Assert.Null(FlowStore.Parse(FlowStore.Serialize(new[] { new FlowDefinition { Name = "a", Steps = { new FlowStep { Command = "x" } } } })).Single().Steps[0].Http);
    }

    [Fact]
    public async Task RealRequestsGoOutAsBuilt()
    {
        // 本機的小伺服器：確認真的送出去的方法、標頭（含中文）、Body、回應的編碼
        int port = 0;
        System.Net.HttpListener? listener = null;
        for (int tries = 0; tries < 5 && listener == null; tries++)
        {
            port = Random.Shared.Next(20000, 60000);
            var l = new System.Net.HttpListener();
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { l.Start(); listener = l; } catch (System.Net.HttpListenerException) { l.Close(); }
        }
        Assert.NotNull(listener);
        using var _ = listener;
        var served = Task.Run(async () =>
        {
            var ctx = await listener!.GetContextAsync();
            var req = ctx.Request;
            using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
            var got = $"{req.HttpMethod}|{req.Url!.PathAndQuery}|{req.Headers["Authorization"]}|{req.ContentType}|{await reader.ReadToEndAsync()}";
            var bytes = Encoding.UTF8.GetBytes("{\"echo\": " + JsonSerializer.Serialize(got) + ", \"id\": 12}");
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers["X-Job"] = "j-1";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });
        var step = new HttpStep
        {
            Method = "PUT", Url = $"http://127.0.0.1:{port}/api/訂單/{{id}}?q={{q}}", Auth = "bearer", AuthValue = "{secret:erp}",
            BodyType = "json", Body = "{\"note\": \"{q}\"}", Extract = { new("echo", "echo"), new("job", "header:X-Job") },
        };
        var call = Build(step, V(("id", "A/1"), ("q", "中 & 文")));
        var (r, values) = await HttpRunner.RunAsync(step, call, null, null, TimeSpan.FromSeconds(20), default);
        await served;
        Assert.True(r.Succeeded, r.Tail);
        Assert.Equal("j-1", values["job"]);
        var parts = values["echo"].Split('|');
        Assert.Equal("PUT", parts[0]);
        Assert.Equal("/api/%E8%A8%82%E5%96%AE/A%2F1?q=%E4%B8%AD%20%26%20%E6%96%87", parts[1]);
        Assert.Equal("Bearer eyJhbGciOi.secret.sig", parts[2]);
        Assert.Equal("application/json; charset=utf-8", parts[3]);
        Assert.Equal("{\"note\": \"中 & 文\"}", parts[4]);
        Assert.DoesNotContain("secret.sig", r.Tail);
    }

    // ───────── curl ─────────

    [Fact]
    public void CurlFromApiDocsBecomesAStep()
    {
        var s = Curl.Parse("""
            curl -X POST 'https://erp.local/api/orders?x=1' \
              -H 'Authorization: Bearer eyJhbGc.abc.def' \
              -H "X-Team: 會計" \
              -H 'Content-Type: application/json' \
              --data-raw '{"name":"A001","qty":2}' --max-time 15 -sS
            """, out var notes)!;
        Assert.Equal("POST", s.Method);
        Assert.Equal("https://erp.local/api/orders?x=1", s.Url);
        Assert.Equal("bearer", s.Auth);
        Assert.Equal("eyJhbGc.abc.def", s.AuthValue);
        Assert.Equal("json", s.BodyType);
        Assert.Contains("\"qty\": 2", s.Body); // 排好版
        Assert.Single(s.Headers);
        Assert.Equal("會計", s.Headers[0].Value);
        Assert.Equal(15, s.TimeoutSeconds);
        Assert.Empty(notes);
    }

    [Fact]
    public void CurlFromChromeCmdAndBashFormats()
    {
        // Chrome 開發者工具「複製為 cURL (cmd)」
        var cmd = Curl.Parse("curl ^\"https://erp.local/api/save^\" ^\n  -H ^\"accept: */*^\" ^\n  -H ^\"sec-fetch-mode: cors^\" ^\n  -H ^\"content-type: application/json^\" ^\n  --data-raw ^\"^{^\\^\"a^\\^\":^\\^\"中 文^\\^\"^}^\"", out var notes)!;
        Assert.Equal("https://erp.local/api/save", cmd.Url);
        Assert.Equal("POST", cmd.Method);
        Assert.Equal("json", cmd.BodyType);
        Assert.Equal("中 文", JsonDocument.Parse(cmd.Body).RootElement.GetProperty("a").GetString());
        Assert.Single(cmd.Headers); // sec-fetch-mode 略過
        Assert.Contains(notes, n => n.Contains("瀏覽器"));

        // bash 的 $'…'、-u、表單
        var form = Curl.Parse("curl $'https://x/login' -u 'pet:p\\w' -d 'a=1&b=%E4%B8%AD+x' --data-urlencode 'c=d&e' -k", out notes)!;
        Assert.Equal("basic", form.Auth);
        Assert.Equal("pet", form.AuthName);
        Assert.Equal("p\\w", form.AuthValue); // 單引號裡的 \ 是原樣
        Assert.Equal("form", form.BodyType);
        Assert.Equal("a=1\nb=中 x\nc=d&e", form.Body);
        Assert.Contains(notes, n => n.Contains("-k"));

        Assert.Null(Curl.Parse("curl -H 'a: b'", out notes));
        Assert.Equal("GET", Curl.Parse("curl https://x/ -G -d q=1", out _)!.Method);
        Assert.Equal("https://x/?q=1", Curl.Parse("curl https://x/ -G -d q=1", out _)!.Url);
        Assert.Equal("PUT", Curl.Parse("curl -XPUT https://x/", out _)!.Method);
    }

    [Fact]
    public void StepsCopiedAsCurlComeBackTheSame()
    {
        var steps = new[]
        {
            new HttpStep
            {
                Method = "PATCH", Url = "https://erp.local/orders/{id}", Headers = { new("X-Note", "it's {flow}") },
                Auth = "bearer", AuthValue = "{secret:erp}", BodyType = "json", Body = "{\n  \"status\": \"{status}\"\n}", TimeoutSeconds = 90,
            },
            new HttpStep { Method = "POST", Url = "https://x/login", Auth = "basic", AuthName = "pet", AuthValue = "{secret:pw}", BodyType = "form", Body = "a=1\nnote={flow} & more" },
            new HttpStep { Url = "https://x/ping", Auth = "header", AuthName = "X-Api-Key", AuthValue = "{secret:k}" },
        };
        foreach (var s in steps)
        {
            var text = Curl.Format(s);
            Assert.DoesNotContain("eyJ", text); // 只寫 {secret:名稱}，不會把金鑰的值複製出去
            var back = Curl.Parse(text, out var notes)!;
            Assert.Empty(notes);
            Assert.Equal(s.Method, back.Method);
            Assert.Equal(s.Url, back.Url);
            Assert.Equal(s.Body, back.Body);
            Assert.Equal(s.BodyType, back.BodyType);
            Assert.Equal(s.TimeoutSeconds, back.TimeoutSeconds);
            if (s.Auth != "header")
            {
                Assert.Equal(s.Auth, back.Auth);
                Assert.Equal(s.AuthValue, back.AuthValue);
            }
            Assert.Equal(s.Headers.Select(h => h.Name + "=" + h.Value), back.Headers.Where(h => h.Name != "X-Api-Key").Select(h => h.Name + "=" + h.Value));
        }
    }
}

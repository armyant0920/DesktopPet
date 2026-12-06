using System.Text;
using DesktopPet.App.Platform;
using DesktopPet.Core.Features.Flows;

namespace DesktopPet.App.UI;

/// <summary>
/// 流程的一步：呼叫 API。填網址、驗證（JWT、帳號密碼、自訂標頭）、Body（JSON、表單、文字）就好，不用自己寫 curl；
/// 可以貼上 curl、複製成 curl、先送出測試看回應。
/// </summary>
internal sealed class HttpStepDialog : Form
{
    private static readonly string[] AuthLabels = { "不用", "Bearer Token（JWT）", "帳號密碼（Basic）", "自訂標頭（API Key）" };
    private static readonly string[] BodyLabels = { "沒有", "JSON", "表單（一行一個 名稱=值）", "純文字" };
    private static readonly Dictionary<string, string> TestValues = new(StringComparer.OrdinalIgnoreCase);

    private readonly TextBox _name, _url, _authName, _authValue, _headers, _contentType, _body, _expect, _extract;
    private readonly ComboBox _method, _auth, _bodyType;
    private readonly NumericUpDown _retries, _retrySeconds, _timeout;
    private readonly CheckBox _always;
    private readonly Button _test, _pretty;
    private readonly Label _notes;
    private readonly IReadOnlyCollection<string> _known;
    private readonly Func<Dictionary<string, string>> _sample;
    private CancellationTokenSource? _testing;

    public FlowStep Result => new()
    {
        Name = _name.Text.Trim(),
        Http = Collect(),
        Always = _always.Checked,
        TimeoutMinutes = 0, // 每次請求有自己的逾時，再試的次數也有上限
    };

    /// <param name="known">這一步拿得到的參數名稱（內建的＋前面的步驟取出的）。</param>
    /// <param name="sample">送出測試時用的參數值（這個流程現在開始的話）。</param>
    public HttpStepDialog(FlowStep? current, int index, IReadOnlyCollection<string> known, Func<Dictionary<string, string>> sample)
    {
        _known = known;
        _sample = sample;
        var h = current?.Http ?? new HttpStep();
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"步驟 {index + 1}：呼叫 API";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(720, 700);
        Padding = new Padding(12);
        var mono = new Font("Consolas", 9.5f);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 12, AutoScroll = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 6, 0) };
        Label Note(string t) => new() { Text = t, AutoSize = true, Padding = new Padding(2, 6, 2, 0) };
        FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
        int row = 0;

        _name = new TextBox { Dock = DockStyle.Fill, Text = current?.Name ?? "", PlaceholderText = "例如：登入、上傳結果（空白 = 步驟 " + (index + 1) + "）" };
        grid.Controls.Add(L("名稱"), 0, row);
        grid.Controls.Add(_name, 1, row++);

        // ── 請求 ──
        var req = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0) };
        req.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        req.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _method = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDown };
        _method.Items.AddRange(HttpTemplate.Methods);
        _method.Text = h.Method;
        _url = new TextBox { Dock = DockStyle.Fill, Text = h.Url, Font = mono, PlaceholderText = "https://erp.local/api/v1/orders/{id}" };
        req.Controls.Add(_method, 0, 0);
        req.Controls.Add(_url, 1, 0);
        grid.Controls.Add(L("網址"), 0, row);
        grid.Controls.Add(req, 1, row++);

        // ── 驗證 ──
        var auth = Row();
        _auth = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        _auth.Items.AddRange(AuthLabels);
        _auth.SelectedIndex = Math.Max(0, Array.IndexOf(HttpTemplate.AuthKinds, h.Auth));
        _authName = new TextBox { Width = 140, Text = h.AuthName ?? "" };
        _authValue = new TextBox { Width = 250, Text = h.AuthValue ?? "", Font = mono };
        var keys = new Button { Text = "金鑰…", AutoSize = true };
        keys.Click += (_, _) => PickSecret();
        auth.Controls.AddRange(new Control[] { _auth, _authName, _authValue, keys });
        grid.Controls.Add(L("驗證"), 0, row);
        grid.Controls.Add(auth, 1, row++);

        // ── 標頭 ──
        _headers = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, Height = 54, ScrollBars = ScrollBars.Vertical, Font = mono, AcceptsReturn = true,
            Text = string.Join(Environment.NewLine, h.Headers.Select(x => $"{x.Name}: {x.Value}")),
            PlaceholderText = "一行一個，例如  X-Team: 會計",
        };
        grid.Controls.Add(L("標頭"), 0, row);
        grid.Controls.Add(_headers, 1, row++);

        // ── Body ──
        var bodyRow = Row();
        _bodyType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        _bodyType.Items.AddRange(BodyLabels);
        _bodyType.SelectedIndex = Math.Max(0, Array.IndexOf(HttpTemplate.BodyKinds, h.BodyType));
        _contentType = new TextBox { Width = 200, Text = h.ContentType ?? "", PlaceholderText = "Content-Type（空白 = text/plain）" };
        _pretty = new Button { Text = "排版", AutoSize = true };
        bodyRow.Controls.AddRange(new Control[] { _bodyType, _contentType, _pretty });
        grid.Controls.Add(L("Body"), 0, row);
        grid.Controls.Add(bodyRow, 1, row++);
        _body = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, Height = 130, ScrollBars = ScrollBars.Both, WordWrap = false, Font = mono,
            AcceptsReturn = true, AcceptsTab = true, Text = h.Body.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
        };
        grid.Controls.Add(_body, 1, row++);
        _pretty.Click += (_, _) =>
        {
            if (JsonPick.Pretty(_body.Text, mask: false) is { } p) _body.Text = p.Replace("\n", Environment.NewLine);
            else Notes("⚠ 現在的內容不是正確的 JSON（有 {參數} 寫在引號外面的話，排版前先確認格式）");
        };

        // ── 成功、再試 ──
        var ok = Row();
        _expect = new TextBox { Width = 220, Text = h.Expect ?? "", PlaceholderText = "（空白 = 不看）" };
        ok.Controls.AddRange(new Control[] { Note("狀態碼 2xx，而且回應裡有"), _expect });
        grid.Controls.Add(L("成功"), 0, row);
        grid.Controls.Add(ok, 1, row++);

        var retry = Row();
        _retrySeconds = new NumericUpDown { Minimum = 1, Maximum = 3600, Width = 60, Value = Math.Clamp(h.RetrySeconds, 1, 3600) };
        _retries = new NumericUpDown { Minimum = 0, Maximum = 1000, Width = 60, Value = Math.Clamp(h.Retries, 0, 1000) };
        _timeout = new NumericUpDown { Minimum = 1, Maximum = 600, Width = 60, Value = Math.Clamp(h.TimeoutSeconds, 1, 600) };
        retry.Controls.AddRange(new Control[] { Note("沒成功時每"), _retrySeconds, Note("秒再試，最多"), _retries, Note("次（等 API 做完用）；每次最多等"), _timeout, Note("秒") });
        grid.Controls.Add(L("再試"), 0, row);
        grid.Controls.Add(retry, 1, row++);

        // ── 取值 ──
        _extract = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, Height = 54, ScrollBars = ScrollBars.Vertical, Font = mono, AcceptsReturn = true,
            Text = string.Join(Environment.NewLine, h.Extract.Select(x => $"{x.Name} = {x.Value}")),
            PlaceholderText = "一行一個 名稱 = 路徑，例如  token = access_token　id = data.items[0].id　loc = header:Location",
        };
        grid.Controls.Add(L("取值"), 0, row);
        grid.Controls.Add(_extract, 1, row++);
        var extractHelp = new Label
        {
            Text = "取出的值給後面的步驟用 {名稱}（腳本是環境變數 PET_名稱）。下一步的驗證選 Bearer、值寫 {token}，就是先登入再呼叫。",
            AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.FromArgb(80, 80, 90),
        };
        grid.Controls.Add(extractHelp, 1, row++);

        _always = new CheckBox
        {
            Text = "前面的步驟失敗了也執行（例如把 {status} 回報給 API）",
            AutoSize = true, Checked = current?.Always ?? false, Padding = new Padding(0, 4, 0, 0),
        };
        grid.Controls.Add(_always, 1, row++);

        _notes = new Label { AutoSize = true, MaximumSize = new Size(680, 0), ForeColor = Color.FromArgb(150, 90, 20), Padding = new Padding(0, 6, 0, 0) };
        grid.Controls.Add(_notes, 0, row);
        grid.SetColumnSpan(_notes, 2);

        // ── 按鈕 ──
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "確定", AutoSize = true };
        save.Click += (_, _) => Finish();
        _test = new Button { Text = "送出測試…", AutoSize = true };
        _test.Click += async (_, _) => await TestAsync();
        var paste = new Button { Text = "貼上 curl…", AutoSize = true };
        paste.Click += (_, _) => PasteCurl();
        var copy = new Button { Text = "複製成 curl", AutoSize = true };
        copy.Click += (_, _) => CopyCurl();
        buttons.Controls.AddRange(new Control[] { cancel, save, _test, copy, paste });

        Controls.Add(grid);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;
        _auth.SelectedIndexChanged += (_, _) => UpdateAuth();
        _bodyType.SelectedIndexChanged += (_, _) => UpdateBody();
        foreach (var c in new Control[] { _url, _authName, _authValue, _headers, _body, _extract })
            c.TextChanged += (_, _) => UpdateNotes();
        FormClosed += (_, _) => _testing?.Cancel();
        UpdateAuth();
        UpdateBody();
        UpdateNotes();
        ResumeLayout(true);
    }

    private string AuthKind => HttpTemplate.AuthKinds[Math.Max(0, _auth.SelectedIndex)];
    private string BodyKind => HttpTemplate.BodyKinds[Math.Max(0, _bodyType.SelectedIndex)];

    private void UpdateAuth()
    {
        var k = AuthKind;
        _authName.Visible = k is "basic" or "header";
        _authValue.Visible = k != "none";
        _authName.PlaceholderText = k == "basic" ? "帳號" : "標頭名稱，例如 X-Api-Key";
        _authValue.PlaceholderText = k switch
        {
            "bearer" => "{secret:名稱}，或前一步取出的 {token}",
            "basic" => "密碼：{secret:名稱}",
            _ => "值：{secret:名稱}",
        };
        UpdateNotes();
    }

    private void UpdateBody()
    {
        var k = BodyKind;
        _body.Enabled = k != "none";
        _contentType.Visible = k == "text";
        _pretty.Visible = k == "json";
        _body.PlaceholderText = k switch
        {
            "json" => "{\"name\": \"{flow}\", \"count\": {count}}　← 字串的參數寫在引號裡，數字寫在外面",
            "form" => "user=pet" + Environment.NewLine + "password={secret:erp}",
            _ => "",
        };
    }

    /// <summary>畫面上的設定。</summary>
    private HttpStep Collect()
    {
        var s = new HttpStep
        {
            Method = string.IsNullOrWhiteSpace(_method.Text) ? "GET" : _method.Text.Trim().ToUpperInvariant(),
            Url = _url.Text.Trim(),
            Headers = Pairs(_headers.Text, ':'),
            Auth = AuthKind,
            AuthName = _authName.Text.Trim() is { Length: > 0 } n && AuthKind is "basic" or "header" ? n : null,
            AuthValue = AuthKind != "none" && _authValue.Text.Length > 0 ? _authValue.Text.Trim() : null,
            BodyType = BodyKind,
            Body = BodyKind == "none" ? "" : _body.Text.Replace("\r\n", "\n"),
            ContentType = BodyKind == "text" && _contentType.Text.Trim().Length > 0 ? _contentType.Text.Trim() : null,
            Expect = _expect.Text.Length > 0 ? _expect.Text : null,
            Extract = Pairs(_extract.Text, '='),
            Retries = (int)_retries.Value,
            RetrySeconds = (int)_retrySeconds.Value,
            TimeoutSeconds = (int)_timeout.Value,
        };
        s.Normalize();
        return s;
    }

    /// <summary>「名稱: 值」或「名稱 = 值」一行一個。</summary>
    private static List<HttpField> Pairs(string text, char sep)
    {
        var list = new List<HttpField>();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            if (raw.Trim().Length == 0) continue;
            int i = raw.IndexOf(sep);
            list.Add(i < 0 ? new HttpField(raw.Trim(), "") : new HttpField(raw[..i].Trim(), raw[(i + 1)..].Trim()));
        }
        return list;
    }

    private void Notes(string text) => _notes.Text = text;

    private void UpdateNotes()
    {
        var s = Collect();
        var notes = new List<string>();
        var unknown = HttpTemplate.VarNames(s).Where(n => !_known.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
            notes.Add("ⓘ " + string.Join("、", unknown.Select(u => "{" + u + "}")) + " 不是內建的參數：要由前面的步驟取出（取值）或 ::pet set，不然這一步不會送出。");
        var missing = HttpTemplate.SecretNames(s).Where(n => !SecretStore.Has(n)).ToList();
        if (missing.Count > 0)
            notes.Add("⚠ 還沒有這些金鑰：" + string.Join("、", missing) + "（按「金鑰…」新增）");
        if (s.Auth != "none" && s.AuthValue is { Length: > 0 } v && !v.Contains('{'))
            notes.Add("⚠ " + (s.Auth == "basic" ? "密碼" : "Token") + "直接寫在流程裡：flows.json 是明碼，匯出流程時也會帶出去。按「金鑰…」存成金鑰比較安全。");
        notes.AddRange(HttpTemplate.Check(s).Select(p => "⚠ " + p));
        Notes(string.Join("\n", notes));
    }

    private void PickSecret()
    {
        // 直接寫在欄位裡的 Token、密碼：帶進去，存成金鑰之後換成 {secret:名稱}
        var raw = _authValue.Text.Trim();
        bool literal = AuthKind != "none" && raw.Length > 0 && !raw.Contains('{');
        var current = HttpTemplate.SecretNames(new HttpStep { AuthValue = raw }).FirstOrDefault();
        using var dlg = new SecretsDialog(current, literal ? raw : null);
        dlg.ShowDialog(this);
        if (dlg.Chosen is { } name && AuthKind != "none") _authValue.Text = "{secret:" + name + "}";
        UpdateNotes();
    }

    private void PasteCurl()
    {
        var text = AskText("貼上 curl", "貼上 curl 指令（API 文件的範例、Postman 的 Code → cURL、Chrome 開發者工具的 Copy as cURL 都可以）：",
            Clipboard.ContainsText() && Clipboard.GetText().TrimStart().StartsWith("curl", StringComparison.OrdinalIgnoreCase) ? Clipboard.GetText() : "");
        if (string.IsNullOrWhiteSpace(text)) return;
        var s = Curl.Parse(text, out var notes);
        if (s == null)
        {
            MessageBox.Show(this, "看不懂這個 curl 指令：" + string.Join("、", notes), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_url.Text.Trim().Length > 0 && MessageBox.Show(this, "要用貼上的 curl 換掉目前的設定嗎？（取值、再試的設定會留著）", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        _method.Text = s.Method;
        _url.Text = s.Url;
        _headers.Text = string.Join(Environment.NewLine, s.Headers.Select(x => $"{x.Name}: {x.Value}"));
        _auth.SelectedIndex = Math.Max(0, Array.IndexOf(HttpTemplate.AuthKinds, s.Auth));
        _authName.Text = s.AuthName ?? "";
        _authValue.Text = s.AuthValue ?? "";
        _bodyType.SelectedIndex = Math.Max(0, Array.IndexOf(HttpTemplate.BodyKinds, s.BodyType));
        _body.Text = s.Body.Replace("\n", Environment.NewLine);
        _contentType.Text = s.ContentType ?? "";
        _timeout.Value = Math.Clamp(s.TimeoutSeconds, 1, 600);
        UpdateNotes();
        if (notes.Count > 0) Notes(_notes.Text + (_notes.Text.Length > 0 ? "\n" : "") + "ⓘ 貼上時" + string.Join("、", notes));
    }

    private void CopyCurl()
    {
        try
        {
            Clipboard.SetText(Curl.Format(Collect()).Replace("\n", Environment.NewLine));
            Notes("已複製成 curl（bash 格式，Postman 可以直接匯入）。參數和金鑰照設定寫成 {名稱}、{secret:名稱}，不會把金鑰的值複製出去。");
        }
        catch (Exception ex)
        {
            Notes("⚠ 複製不了：" + ex.Message);
        }
    }

    private async Task TestAsync()
    {
        var s = Collect();
        if (HttpTemplate.Check(s) is { Count: > 0 } problems)
        {
            Notes("⚠ " + string.Join("\n⚠ ", problems));
            return;
        }
        var vars = _sample();
        // 前面的步驟才會給的值：問一下測試用的值
        var need = HttpTemplate.VarNames(s).Where(n => !vars.ContainsKey(n)).ToList();
        if (need.Count > 0)
        {
            var text = AskText("測試用的值", "這些參數要由前面的步驟給，請填測試用的值（一行一個 名稱=值）：",
                string.Join(Environment.NewLine, need.Select(n => n + "=" + TestValues.GetValueOrDefault(n, ""))));
            if (text == null) return;
            foreach (var p in Pairs(text, '='))
            {
                vars[p.Name] = p.Value;
                TestValues[p.Name] = p.Value;
            }
        }
        var call = HttpTemplate.Build(s, vars, SecretStore.Get, out var problem);
        if (call == null)
        {
            Notes("⚠ " + problem);
            return;
        }
        if (call.Method is not ("GET" or "HEAD" or "OPTIONS") && MessageBox.Show(this,
                $"會真的送出：\n{call.Display}\n\n確定要送出嗎？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _test.Enabled = false;
        Notes("送出中…");
        _testing = new CancellationTokenSource();
        var sb = new StringBuilder();
        sb.Append(call.Display).Append("\r\n\r\n");
        try
        {
            var reply = await HttpRunner.SendAsync(call, TimeSpan.FromSeconds(s.TimeoutSeconds), _testing.Token);
            if (IsDisposed) return;
            sb.Append($"HTTP {reply.Status} {reply.Reason}（{reply.Elapsed.TotalSeconds:0.00} 秒）\r\n");
            var why = HttpRunner.Verdict(s, reply);
            sb.Append(why == null ? "✔ 算成功" : "✘ 不算成功：" + why).Append("\r\n");
            if (why == null && s.Extract.Count > 0)
            {
                sb.Append("\r\n取值：\r\n");
                foreach (var e in s.Extract)
                    sb.Append("  {").Append(e.Name).Append("} = ")
                      .Append(JsonPick.TryPick(reply.Body, reply.Headers, e.Value, out var v) ? v : "（找不到 " + e.Value + "）").Append("\r\n");
            }
            sb.Append("\r\n回應的標頭：\r\n");
            foreach (var (k, v) in reply.Headers.Take(30)) sb.Append("  ").Append(k).Append(": ").Append(v).Append("\r\n");
            sb.Append("\r\n回應：\r\n").Append((JsonPick.Pretty(reply.Body, mask: false) ?? reply.Body).Replace("\r\n", "\n").Replace("\n", "\r\n"));
            if (reply.Truncated) sb.Append("\r\n…（回應太長，只讀了前面一段）");
            Notes(why == null ? "✔ 測試成功" : "✘ " + why);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            sb.Append("送不出去：").Append(ex is HttpRequestException hre ? hre.InnerException?.Message ?? hre.Message : ex.Message);
            Notes("✘ 送不出去：" + ex.Message);
        }
        finally
        {
            if (!IsDisposed) _test.Enabled = true;
        }
        ShowText("測試結果", HttpTemplate.Mask(sb.ToString(), call.Secrets));
    }

    private void Finish()
    {
        var s = Collect();
        if (HttpTemplate.Check(s) is { Count: > 0 } problems)
        {
            Notes("⚠ " + string.Join("\n⚠ ", problems));
            return;
        }
        var missing = HttpTemplate.SecretNames(s).Where(n => !SecretStore.Has(n)).ToList();
        if (missing.Count > 0 && MessageBox.Show(this, "還沒有這些金鑰：" + string.Join("、", missing) + "\n\n執行時這一步會沒辦法送出。還是要儲存嗎？", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>問一段文字（取消 = null）。</summary>
    private string? AskText(string title, string prompt, string initial)
    {
        using var f = new Form
        {
            Text = title, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.Sizable, MinimizeBox = false,
            ShowInTaskbar = false, TopMost = true, ClientSize = new Size(620, 340), Padding = new Padding(10),
            AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi,
        };
        var label = new Label { Text = prompt, Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(600, 0), Padding = new Padding(0, 0, 0, 6) };
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, AcceptsReturn = true,
            Font = new Font("Consolas", 9.5f), Text = initial,
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "確定", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        f.Controls.Add(box);
        f.Controls.Add(label);
        f.Controls.Add(buttons);
        f.CancelButton = cancel;
        return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    private void ShowText(string title, string text)
    {
        using var f = new Form
        {
            Text = title, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.Sizable, MinimizeBox = false,
            ShowInTaskbar = false, TopMost = true, ClientSize = new Size(680, 500), Padding = new Padding(10),
            AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi,
        };
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font("Consolas", 9.5f), Text = text, BackColor = SystemColors.Window,
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var close = new Button { Text = "關閉", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.Add(close);
        f.Controls.Add(box);
        f.Controls.Add(buttons);
        f.CancelButton = close;
        f.ShowDialog(this);
    }
}

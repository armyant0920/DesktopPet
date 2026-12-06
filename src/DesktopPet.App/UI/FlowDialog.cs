using DesktopPet.Core.Features.Flows;

namespace DesktopPet.App.UI;

/// <summary>
/// 設定一個流程：什麼時候開始（觸發）＋照順序執行哪些指令（步驟）。
/// 寵物只負責觸發、串接、回報；搬檔、寫資料庫、寄信等等是你自己的腳本與 API 的事。
/// </summary>
internal sealed class FlowDialog : Form
{
    public const string VarsHelp =
        "指令裡可以用的參數（寫 {名稱}；環境變數是 PET_名稱，例如 %PET_FOLDER%）：\n"
        + "{folder} 盯著的資料夾（交給寵物的檔案：所在的資料夾）　{reason} 為什麼開始（manual／schedule／folder／after／startup／files）\n"
        + "{run} 第幾次成功執行（1 = 第一次）　{last_ok} 上次成功的時間　{time} {date} 這次開始的時間、日期\n"
        + "{status} 到目前為止 ok 或 failed　{failed_step} 失敗的步驟　{after} {after_status} 接在哪個流程後面、它的結果\n"
        + "{file} 交給寵物的檔案　{files} 所有檔案（都加了引號）　{files_list} 檔案清單（一行一個）　{count} 幾個檔案\n"
        + "前面的步驟印出 ::pet set 名稱=值，後面的步驟就能用 {名稱}；印出 ::pet skip 原因 = 這次不用做，安靜結束。\n"
        + "路徑可能有空白，請加引號，例如 \"{folder}\"。";

    private readonly FlowDefinition _flow;
    private readonly IReadOnlyList<FlowDefinition> _all;
    private readonly TextBox _name;
    private readonly ComboBox _kind, _pet, _notify, _after, _when;
    private readonly Panel _schedulePanel, _folderPanel, _afterPanel, _filesPanel, _plainPanel;
    private readonly Label _plainText;
    private readonly RadioButton _every, _daily;
    private readonly NumericUpDown _everyMinutes, _quiet, _rescan;
    private readonly TextBox _times, _folder, _pattern, _ignore;
    private readonly CheckBox[] _days = new CheckBox[7];
    private readonly CheckBox _catchUp, _subfolders, _once, _background, _eachFile;
    private readonly TextBox _filesPattern;
    private readonly ListBox _steps;
    private readonly Label _problems;
    private readonly List<(string? Id, string Name)> _pets;

    public FlowDefinition Result => _flow;
    public bool RunNow { get; private set; }

    private static readonly FlowTriggerKind[] Kinds =
        { FlowTriggerKind.Manual, FlowTriggerKind.Schedule, FlowTriggerKind.Folder, FlowTriggerKind.AfterFlow, FlowTriggerKind.Startup, FlowTriggerKind.Files };

    public FlowDialog(FlowDefinition draft, IReadOnlyList<FlowDefinition> all, List<(string? Id, string Name)> pets, bool isNew)
    {
        _flow = draft;
        _all = all;
        _pets = pets;
        var t = draft.Trigger;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = isNew ? "新增流程" : $"修改流程「{draft.Name}」";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = true;
        TopMost = true;
        ClientSize = new Size(660, 700);
        Padding = new Padding(12);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 9, AutoScroll = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Label L(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 6, 0) };
        FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
        Label Note(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(4, 6, 0, 0) };

        var intro = new Label
        {
            Text = "寵物負責「什麼時候開始」，照順序執行你的腳本、程式或 API 呼叫，再告訴你結果。\n"
                + "步驟失敗就停下來（勾了「失敗了也執行」的步驟還是會跑），寵物會叫你。",
            AutoSize = true, MaximumSize = new Size(630, 0), Padding = new Padding(0, 0, 0, 6),
        };
        grid.Controls.Add(intro, 0, 0);
        grid.SetColumnSpan(intro, 2);

        _name = new TextBox { Dock = DockStyle.Fill, Text = draft.Name, PlaceholderText = "例如：上傳資料夾、每日報表" };
        grid.Controls.Add(L("名稱"), 0, 1);
        grid.Controls.Add(_name, 1, 1);

        _kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, MaxDropDownItems = 10 };
        _kind.Items.AddRange(new object[] { "手動（你叫牠才開始）", "定時", "資料夾有變化", "接在別的流程後面", "DesktopPet 開啟時", "拖檔案給寵物" });
        _kind.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, t.Kind));
        grid.Controls.Add(L("開始"), 0, 2);
        grid.Controls.Add(_kind, 1, 2);

        // ── 定時 ──
        _schedulePanel = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0) };
        var everyRow = Row();
        _every = new RadioButton { Text = "每", AutoSize = true, Checked = t.EveryMinutes > 0 || t.At.Count == 0 };
        _everyMinutes = new NumericUpDown { Minimum = 1, Maximum = 7 * 1440, Width = 70, Value = Math.Clamp(t.EveryMinutes > 0 ? t.EveryMinutes : 60, 1, 7 * 1440) };
        everyRow.Controls.AddRange(new Control[] { _every, _everyMinutes, Note("分鐘一次") });
        var dailyRow = Row();
        _daily = new RadioButton { Text = "每天", AutoSize = true, Checked = !_every.Checked };
        _times = new TextBox { Width = 200, Text = string.Join(", ", t.At), PlaceholderText = "09:00, 13:30" };
        dailyRow.Controls.AddRange(new Control[] { _daily, _times, Note("（可以寫好幾個時間）") });
        var daysRow = Row();
        daysRow.Padding = new Padding(20, 0, 0, 0);
        string[] dayNames = { "日", "一", "二", "三", "四", "五", "六" };
        foreach (var d in new[] { 1, 2, 3, 4, 5, 6, 0 })
        {
            _days[d] = new CheckBox { Text = dayNames[d], AutoSize = true, Checked = t.Days.Count == 0 || t.Days.Contains(d) };
            daysRow.Controls.Add(_days[d]);
        }
        _catchUp = new CheckBox { Text = "電腦關著時錯過的，開啟 DesktopPet 後補跑一次", AutoSize = true, Checked = t.CatchUp };
        _schedulePanel.Controls.AddRange(new Control[] { everyRow, dailyRow, daysRow, _catchUp });

        // ── 資料夾 ──
        _folderPanel = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Fill, Margin = new Padding(0) };
        var fp = (TableLayoutPanel)_folderPanel;
        fp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _folder = new TextBox { Dock = DockStyle.Fill, Text = t.Folder ?? "", PlaceholderText = @"D:\收件匣 或 \\server\share\上傳" };
        var browse = new Button { Text = "選擇…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "要盯著哪個資料夾", UseDescriptionForTitle = true };
            if (Directory.Exists(_folder.Text)) dlg.SelectedPath = _folder.Text;
            if (dlg.ShowDialog(this) == DialogResult.OK) _folder.Text = dlg.SelectedPath;
        };
        fp.Controls.Add(L("資料夾"), 0, 0);
        fp.Controls.Add(_folder, 1, 0);
        fp.Controls.Add(browse, 2, 0);
        _pattern = new TextBox { Dock = DockStyle.Fill, Text = t.Pattern ?? "", PlaceholderText = "*.pdf;*.xlsx（空白 = 全部的檔案）" };
        fp.Controls.Add(L("只看"), 0, 1);
        fp.Controls.Add(_pattern, 1, 1);
        fp.SetColumnSpan(_pattern, 2);
        _ignore = new TextBox { Dock = DockStyle.Fill, Text = t.Ignore ?? "" };
        fp.Controls.Add(L("不算"), 0, 2);
        fp.Controls.Add(_ignore, 1, 2);
        fp.SetColumnSpan(_ignore, 2);
        var folderOpts = Row();
        _subfolders = new CheckBox { Text = "包含子資料夾", AutoSize = true, Checked = t.Subfolders };
        _quiet = new NumericUpDown { Minimum = 0, Maximum = 3600, Width = 60, Value = Math.Clamp(t.QuietSeconds, 0, 3600) };
        folderOpts.Controls.AddRange(new Control[] { _subfolders, Note("　變化停了"), _quiet, Note("秒才開始（等檔案複製完）") });
        fp.Controls.Add(folderOpts, 0, 3);
        fp.SetColumnSpan(folderOpts, 3);
        var rescanRow = Row();
        _rescan = new NumericUpDown { Minimum = 0, Maximum = 1440, Width = 60, Value = Math.Clamp(t.RescanMinutes, 0, 1440) };
        rescanRow.Controls.AddRange(new Control[] { Note("每"), _rescan, Note("分鐘重新掃描一次（網路磁碟不一定會通知變化；0 = 每小時）") });
        fp.Controls.Add(rescanRow, 0, 4);
        fp.SetColumnSpan(rescanRow, 3);
        var folderNote = new Label
        {
            Text = "第一次看到資料夾時，裡面已經有檔案就會開始一次（一次性的整批）；之後檔案新增、修改、刪除才會再開始。\n"
                + "流程跑完時資料夾的樣子會記下來當作基準；跑的時候才放進來的檔案也算處理過了。",
            AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.FromArgb(110, 100, 80), Padding = new Padding(0, 4, 0, 0),
        };
        fp.Controls.Add(folderNote, 0, 5);
        fp.SetColumnSpan(folderNote, 3);

        // ── 接在別的流程後面 ──
        _afterPanel = Row();
        _after = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        foreach (var other in all.Where(x => x.Id != draft.Id)) _after.Items.Add(new Choice(other.Id, other.Name));
        _after.SelectedItem = _after.Items.Cast<Choice>().FirstOrDefault(c => c.Id == t.AfterFlow);
        if (_after.SelectedIndex < 0 && _after.Items.Count > 0) _after.SelectedIndex = 0;
        _when = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        _when.Items.AddRange(new object[] { "成功之後", "失敗之後", "結束之後（不管成功失敗）" });
        _when.SelectedIndex = t.When switch { "failed" => 1, "any" => 2, _ => 0 };
        _afterPanel.Controls.AddRange(new Control[] { _after, _when });

        // ── 拖檔案給寵物 ──
        var files = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill, Margin = new Padding(0) };
        files.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        files.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _filesPattern = new TextBox { Dock = DockStyle.Fill, Text = t.Kind == FlowTriggerKind.Files ? t.Pattern ?? "" : "", PlaceholderText = "*.pdf;*.xlsx（空白 = 什麼檔案都可以）" };
        files.Controls.Add(L("檔案"), 0, 0);
        files.Controls.Add(_filesPattern, 1, 0);
        _eachFile = new CheckBox { Text = "每個檔案各跑一次（{file} = 這一個）；不勾 = 整批跑一次（{files}、{files_list}）", AutoSize = true, Checked = t.EachFile };
        files.Controls.Add(_eachFile, 0, 1);
        files.SetColumnSpan(_eachFile, 2);
        var filesNote = new Label
        {
            Text = "把檔案拖到寵物身上時，選單會列出符合的流程。寵物不會搬動或修改檔案，只把路徑交給步驟。也可以從選單「選檔案執行…」。",
            AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.FromArgb(110, 100, 80), Padding = new Padding(0, 4, 0, 0),
        };
        files.Controls.Add(filesNote, 0, 2);
        files.SetColumnSpan(filesNote, 2);
        _filesPanel = files;

        _plainPanel = Row();
        _plainText = new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.FromArgb(110, 100, 80), Padding = new Padding(0, 4, 0, 4) };
        _plainPanel.Controls.Add(_plainText);

        // 一次只顯示一種觸發的設定（看不見的那幾列高度是 0）
        var triggerHost = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        triggerHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var p in new[] { _schedulePanel, _folderPanel, _afterPanel, _filesPanel, _plainPanel })
        {
            p.Dock = DockStyle.Fill;
            triggerHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            triggerHost.Controls.Add(p);
        }
        grid.Controls.Add(triggerHost, 1, 3);

        // ── 步驟 ──
        var stepsBox = new TableLayoutPanel { Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, ColumnCount = 2, Height = 172, Margin = new Padding(0) };
        stepsBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stepsBox.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _steps = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        _steps.DoubleClick += (_, _) => EditStep(_steps.SelectedIndex);
        var stepButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(4, 0, 0, 0) };
        Button B(string text, Action a)
        {
            var b = new Button { Text = text, Width = 86, Margin = new Padding(0, 0, 0, 2) };
            b.Click += (_, _) => a();
            return b;
        }
        stepButtons.Controls.AddRange(new Control[]
        {
            B("新增指令…", () => EditStep(-1)),
            B("新增 API…", () => EditStep(-1, http: true)),
            B("修改…", () => EditStep(_steps.SelectedIndex)),
            B("移除", RemoveStep),
            B("往上", () => MoveStep(-1)),
            B("往下", () => MoveStep(1)),
        });
        stepsBox.Controls.Add(_steps, 0, 0);
        stepsBox.Controls.Add(stepButtons, 1, 0);
        grid.Controls.Add(L("步驟"), 0, 4);
        grid.Controls.Add(stepsBox, 1, 4);

        // ── 選項 ──
        var optRow = Row();
        _pet = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        _pet.Items.Add(new Choice(null, "有空的寵物"));
        foreach (var (id, name) in pets) _pet.Items.Add(new Choice(id, name));
        if (draft.Pet != null && pets.All(p => p.Id != draft.Pet)) _pet.Items.Add(new Choice(draft.Pet, draft.Pet + "（不在桌面上）"));
        _pet.SelectedItem = _pet.Items.Cast<Choice>().FirstOrDefault(c => c.Id == draft.Pet) ?? _pet.Items[0];
        _notify = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
        _notify.Items.AddRange(new object[] { "每次跑完都叫我", "失敗的時候才叫我", "結果變了才叫我（壞掉、恢復各一次）" });
        _notify.SelectedIndex = draft.Notify switch { "failed" => 1, "changed" => 2, _ => 0 };
        optRow.Controls.AddRange(new Control[] { Note("交給"), _pet, Note("　"), _notify });
        grid.Controls.Add(L("寵物"), 0, 5);
        grid.Controls.Add(optRow, 1, 5);

        _once = new CheckBox
        {
            Text = "成功一次之後就不再自動開始（一次性的整批；之後可以從選單「重設」再來一次）",
            AutoSize = true, Checked = draft.Once, MaximumSize = new Size(600, 0),
        };
        _background = new CheckBox
        {
            Text = "背景執行：跑的時候寵物照常活動，要叫你的時候才出現（適合每分鐘檢查 server、API）",
            AutoSize = true, Checked = draft.Background, MaximumSize = new Size(600, 0),
        };
        var checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        checks.Controls.AddRange(new Control[] { _once, _background });
        grid.Controls.Add(checks, 1, 6);

        _problems = new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.FromArgb(190, 70, 20), Padding = new Padding(0, 6, 0, 0) };
        grid.Controls.Add(_problems, 0, 7);
        grid.SetColumnSpan(_problems, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "儲存", AutoSize = true };
        var run = new Button { Text = "儲存並執行一次", AutoSize = true };
        save.Click += (_, _) => Finish(false);
        run.Click += (_, _) => Finish(true);
        var help = new LinkLabel { Text = "參數與腳本怎麼跟寵物說話？", AutoSize = true, Padding = new Padding(0, 8, 30, 0) };
        help.LinkClicked += (_, _) => MessageBox.Show(this, VarsHelp + "\n\n" + MarkerHelp, help.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        buttons.Controls.AddRange(new Control[] { cancel, save, run, help });

        Controls.Add(grid);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;
        _kind.SelectedIndexChanged += (_, _) => UpdateKind();
        _every.CheckedChanged += (_, _) => UpdateKind();
        RefreshSteps();
        UpdateKind();
        ResumeLayout(true);
    }

    private const string MarkerHelp =
        "步驟的腳本也可以印出這些（不會算在輸出裡）：\n"
        + "::pet progress 40 正在上傳　　進度\n"
        + "::pet text 第 3 個檔案　　　　頭上的一句話\n"
        + "::pet needs-you 請插入隨身碟　跳起來叫你（腳本繼續跑）\n\n"
        + "結束代碼 0 = 這一步成功，其他 = 失敗（後面的步驟不跑）。\n"
        + "例子：\n"
        + "  robocopy \"{folder}\" \"\\\\server\\上傳\" /E /XO　（robocopy 的結束代碼 0～7 都算成功，請包在腳本裡判斷）\n"
        + "  呼叫 API：按「新增 API…」填網址、驗證、Body 就好，不用自己寫 curl（也可以貼上 curl）\n"
        + "  powershell -File C:\\scripts\\notify.ps1 -Status {status} -Run {run}";

    private sealed record Choice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private FlowTriggerKind Kind => Kinds[Math.Max(0, _kind.SelectedIndex)];

    private void UpdateKind()
    {
        var k = Kind;
        _schedulePanel.Visible = k == FlowTriggerKind.Schedule;
        _folderPanel.Visible = k == FlowTriggerKind.Folder;
        _afterPanel.Visible = k == FlowTriggerKind.AfterFlow;
        _filesPanel.Visible = k == FlowTriggerKind.Files;
        _plainPanel.Visible = k is FlowTriggerKind.Manual or FlowTriggerKind.Startup || k == FlowTriggerKind.AfterFlow && _after.Items.Count == 0;
        _plainText.Text = k switch
        {
            FlowTriggerKind.Manual => "從「管理流程」、寵物的「交給我做」，或小卡上的按鈕開始。",
            FlowTriggerKind.Startup => "每次開啟 DesktopPet 的幾秒後開始（例如開機時同步一次）。",
            FlowTriggerKind.AfterFlow => "還沒有別的流程可以接。",
            _ => "",
        };
        _everyMinutes.Enabled = _every.Checked;
        _times.Enabled = _daily.Checked;
        foreach (var d in _days) d.Enabled = _daily.Checked;
        _once.Enabled = k is not (FlowTriggerKind.Manual or FlowTriggerKind.Files);
    }

    private void RefreshSteps(int select = -1)
    {
        _steps.BeginUpdate();
        _steps.Items.Clear();
        for (int i = 0; i < _flow.Steps.Count; i++)
        {
            var s = _flow.Steps[i];
            _steps.Items.Add($"{i + 1}. {s.DisplayName(i)}{(s.Always ? "（失敗了也執行）" : "")}　{(s.Http != null ? "API" : ">")} {s.Describe()}");
        }
        _steps.EndUpdate();
        if (select >= 0 && select < _steps.Items.Count) _steps.SelectedIndex = select;
        _problems.Text = "";
    }

    private void EditStep(int index, bool http = false)
    {
        bool add = index < 0 || index >= _flow.Steps.Count;
        var current = add ? null : _flow.Steps[index];
        int i = add ? _flow.Steps.Count : index;
        FlowStep? result;
        if (current?.Http != null || add && http)
        {
            using var dlg = new HttpStepDialog(current, i, KnownBefore(i), () =>
            {
                Collect();
                return FlowVars.Start(_flow, new FlowState(), "manual", DateTime.Now);
            });
            result = dlg.ShowDialog(this) == DialogResult.OK ? dlg.Result : null;
        }
        else
        {
            using var dlg = new FlowStepDialog(current, i, KnownBefore(i));
            result = dlg.ShowDialog(this) == DialogResult.OK ? dlg.Result : null;
        }
        if (result == null) return;
        if (add) _flow.Steps.Add(result);
        else _flow.Steps[index] = result;
        RefreshSteps(i);
    }

    /// <summary>第 i 步拿得到的參數：內建的＋前面的 API 步驟取出的（::pet set 的要執行時才知道）。</summary>
    private List<string> KnownBefore(int i)
        => FlowVars.BuiltIn.Concat(_flow.Steps.Take(i).Where(s => s.Http != null).SelectMany(s => s.Http!.Extract.Select(e => e.Name.Trim())))
            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void RemoveStep()
    {
        int i = _steps.SelectedIndex;
        if (i < 0 || i >= _flow.Steps.Count) return;
        _flow.Steps.RemoveAt(i);
        RefreshSteps(Math.Min(i, _flow.Steps.Count - 1));
    }

    private void MoveStep(int delta)
    {
        int i = _steps.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _flow.Steps.Count) return;
        (_flow.Steps[i], _flow.Steps[j]) = (_flow.Steps[j], _flow.Steps[i]);
        RefreshSteps(j);
    }

    /// <summary>把畫面上的值寫回流程。</summary>
    private void Collect()
    {
        var f = _flow;
        f.Name = _name.Text.Trim();
        f.Pet = (_pet.SelectedItem as Choice)?.Id;
        f.Notify = _notify.SelectedIndex switch { 1 => "failed", 2 => "changed", _ => "always" };
        f.Once = _once.Enabled && _once.Checked;
        f.Background = _background.Checked;
        var t = f.Trigger;
        t.Kind = Kind;
        t.EveryMinutes = _every.Checked ? (int)_everyMinutes.Value : 0;
        t.At = _daily.Checked ? FlowSchedule.SplitTimes(_times.Text) : new();
        var days = Enumerable.Range(0, 7).Where(d => _days[d].Checked).ToList();
        t.Days = days.Count == 7 ? new() : days;
        t.CatchUp = _catchUp.Checked;
        t.Folder = string.IsNullOrWhiteSpace(_folder.Text) ? null : _folder.Text.Trim();
        var pattern = Kind == FlowTriggerKind.Files ? _filesPattern.Text : _pattern.Text;
        t.Pattern = string.IsNullOrWhiteSpace(pattern) ? null : pattern.Trim();
        t.EachFile = _eachFile.Checked;
        t.Ignore = string.IsNullOrWhiteSpace(_ignore.Text) ? null : _ignore.Text.Trim();
        t.Subfolders = _subfolders.Checked;
        t.QuietSeconds = (int)_quiet.Value;
        t.RescanMinutes = (int)_rescan.Value;
        t.AfterFlow = (_after.SelectedItem as Choice)?.Id;
        t.When = _when.SelectedIndex switch { 1 => "failed", 2 => "any", _ => "ok" };
    }

    private void Finish(bool run)
    {
        Collect();
        var problems = FlowStore.Problems(_flow, _all.Where(x => x.Id != _flow.Id).Append(_flow));
        if (Kind == FlowTriggerKind.Schedule && _daily.Checked && _flow.Trigger.Days.Count == 0 && Enumerable.Range(0, 7).All(d => !_days[d].Checked))
            problems.Add("定時：請至少勾一天");
        if (Kind == FlowTriggerKind.Folder && _flow.Trigger.Folder is { } folder && !Directory.Exists(Environment.ExpandEnvironmentVariables(folder)))
        {
            // 網路磁碟可能暫時連不上：提醒，但讓你存
            if (MessageBox.Show(this, $"現在找不到資料夾：{folder}\n\n還是要儲存嗎？（連得上時就會開始盯著）", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
        }
        if (problems.Count > 0)
        {
            _problems.Text = "⚠ " + string.Join("\n⚠ ", problems);
            return;
        }
        RunNow = run;
        DialogResult = DialogResult.OK;
        Close();
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using DesktopPet.App.Platform;
using DesktopPet.Core.Features.Files;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Memory;

namespace DesktopPet.App.UI;

/// <summary>
/// 整理檔案：
/// <list type="bullet">
/// <item>「全部重新命名」：不看內容，照規則（全隨機、序號、日期、原檔名＋序號／日期）把資料夾裡的檔案全部改名，
/// 新名稱跨子資料夾也不重複（<see cref="RenamePlan"/>）；右邊即時預覽「原檔名 → 新檔名」</item>
/// <item>「找出重複的檔案」：比內容（大小 → 開頭 → SHA-256，<see cref="DuplicateFinder"/>），一組一組列出、右邊預覽，
/// 勾選的移到「重複的檔案」資料夾或只匯出清單</item>
/// </list>
/// <b>絕不刪除、不覆蓋</b>：每次改名、移走都寫紀錄（<see cref="FileOpLog"/>），「紀錄與復原」可以復原。
/// 掃描、比對、改名都在背景執行緒做。
/// </summary>
internal sealed class FileToolsWindow : Form
{
    public enum Page { Rename, Duplicates }

    /// <summary>開始做一件比較久的事（寵物去忙）。</summary>
    public event Action? Busy;
    /// <summary>做完了（寵物開心一下）；參數 = 有沒有成功做了什麼。</summary>
    public event Action<bool>? Finished;

    private readonly string _logDir;
    private readonly Func<string, string?> _unsafe;

    // 上面：資料夾
    private readonly TextBox _folder;
    private readonly CheckBox _recursive;
    private readonly Button _browse, _logs;
    private readonly TabControl _tabs;
    private readonly TabPage _renamePage, _dupPage;

    // 重新命名
    private readonly RadioButton[] _modes;
    private readonly TextBox _prefix, _dateFormat;
    private readonly NumericUpDown _digits, _start, _randomLength;
    private readonly ComboBox _sort, _dateSource;
    private readonly CheckBox _descending, _lowerExt;
    private readonly Label _ruleProblem, _renameStatus;
    private readonly ListView _renameList;
    private readonly Button _doRename;
    private readonly System.Windows.Forms.Timer _debounce;
    private List<RenameItem> _plan = new();
    private string? _planRoot;
    private int _planVersion;

    // 重複的檔案
    private readonly ComboBox _keep;
    private readonly NumericUpDown _minKb;
    private readonly Button _scan, _cancel, _moveDup, _csv, _open, _reveal;
    private readonly ProgressBar _progress;
    private readonly Label _dupStatus, _info;
    private readonly ListView _dupList;
    private readonly PictureBox _picture;
    private readonly TextBox _text;
    private DuplicateResult? _dups;
    private string? _dupRoot;
    private CancellationTokenSource? _dupCancel;
    private int _previewVersion;
    private bool _checking;

    private List<FileEntry> _files = new();
    private string? _scannedKey;
    private bool _busy;

    private static readonly string[] ModeLabels =
    {
        "全隨機（例如 k3f9x2qa.jpg）",
        "開頭＋序號（例如 旅行_001.jpg）",
        "開頭＋日期（例如 20241231_235959.jpg）",
        "原檔名＋序號（例如 IMG_1234_001.jpg）",
        "原檔名＋日期（例如 IMG_1234_20241231.jpg）",
    };

    private static readonly RenameMode[] ModeValues =
        { RenameMode.Random, RenameMode.Sequence, RenameMode.Date, RenameMode.NameAndNumber, RenameMode.NameAndDate };

    /// <param name="logDir">紀錄放哪裡。</param>
    /// <param name="unsafeFolder">不能改名、移動的資料夾的原因（系統資料夾、整個磁碟）；可以 = null。</param>
    public FileToolsWindow(string logDir, Func<string, string?> unsafeFolder)
    {
        _logDir = logDir;
        _unsafe = unsafeFolder;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "整理檔案";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1080, 640);
        MinimumSize = new Size(760, 440);
        ShowInTaskbar = true;
        KeyPreview = true;
        AllowDrop = true;
        Padding = new Padding(10);

        // ───────── 上面：資料夾 ─────────
        _folder = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "選一個資料夾，或把資料夾拖到這個視窗", Margin = new Padding(0, 0, 6, 0) };
        _browse = new Button { Text = "選擇…", AutoSize = true, Margin = new Padding(0, 0, 10, 0) };
        _recursive = new CheckBox { Text = "包含子資料夾", AutoSize = true, Margin = new Padding(0, 4, 10, 0) };
        _logs = new Button { Text = "紀錄與復原…", AutoSize = true, Margin = new Padding(0) };
        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 5, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0, 0, 0, 8) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "資料夾", AutoSize = true, Margin = new Padding(0, 6, 6, 0) }, 0, 0);
        top.Controls.Add(_folder, 1, 0);
        top.Controls.Add(_browse, 2, 0);
        top.Controls.Add(_recursive, 3, 0);
        top.Controls.Add(_logs, 4, 0);

        _tabs = new TabControl { Dock = DockStyle.Fill };
        _renamePage = new TabPage("全部重新命名") { Padding = new Padding(8) };
        _dupPage = new TabPage("找出重複的檔案") { Padding = new Padding(8) };
        _tabs.TabPages.Add(_renamePage);
        _tabs.TabPages.Add(_dupPage);

        // ───────── 重新命名：左邊規則 ─────────
        var rules = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, Width = 300, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Padding = new Padding(0, 0, 10, 0),
        };
        rules.Controls.Add(Heading("命名方式"));
        _modes = ModeLabels.Select(l => new RadioButton { Text = l, AutoSize = true, Margin = new Padding(3, 2, 0, 2) }).ToArray();
        _modes[1].Checked = true;
        rules.Controls.AddRange(_modes);

        _prefix = new TextBox { Width = 260 };
        _digits = new NumericUpDown { Minimum = 0, Maximum = 9, Value = 0, Width = 60 };
        _start = new NumericUpDown { Minimum = 0, Maximum = 999_999_999, Value = 1, Width = 100 };
        _sort = Combo("檔名", "修改時間", "建立時間", "大小");
        _descending = new CheckBox { Text = "反過來排", AutoSize = true };
        _dateSource = Combo("修改時間", "建立時間", "照片拍攝時間（沒有就用修改時間）");
        _dateSource.Width = 260;
        _dateFormat = new TextBox { Width = 160, Text = "yyyyMMdd_HHmmss" };
        _randomLength = new NumericUpDown { Minimum = 4, Maximum = 32, Value = 8, Width = 60 };
        _lowerExt = new CheckBox { Text = "副檔名改成小寫（.JPG → .jpg）", AutoSize = true, Margin = new Padding(3, 10, 0, 0) };
        _ruleProblem = new Label { AutoSize = true, MaximumSize = new Size(280, 0), ForeColor = Color.Firebrick, Margin = new Padding(3, 8, 0, 0) };

        rules.Controls.Add(Heading("開頭（可以空白）"));
        rules.Controls.Add(_prefix);
        rules.Controls.Add(Heading("序號"));
        rules.Controls.Add(Row(new Label { Text = "位數（0 = 自動）", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _digits,
                               new Label { Text = "從", AutoSize = true, Margin = new Padding(8, 6, 4, 0) }, _start));
        rules.Controls.Add(Row(new Label { Text = "照", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _sort, _descending));
        rules.Controls.Add(Heading("日期"));
        rules.Controls.Add(_dateSource);
        rules.Controls.Add(Row(new Label { Text = "格式", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _dateFormat));
        rules.Controls.Add(Heading("隨機"));
        rules.Controls.Add(Row(new Label { Text = "長度", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _randomLength));
        rules.Controls.Add(_lowerExt);
        rules.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(280, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 10, 0, 0),
            Text = "副檔名一律保留。新名稱在所有子資料夾之間都不重複，之後搬到同一個地方也不會撞名；撞到時自動加 _2、_3。",
        });
        rules.Controls.Add(_ruleProblem);

        // ───────── 重新命名：右邊預覽 ─────────
        _renameList = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, VirtualMode = true, MultiSelect = false,
        };
        _renameList.Columns.Add("原檔名", 260);
        _renameList.Columns.Add("新檔名", 260);
        _renameList.Columns.Add("所在資料夾", 200);
        _renameList.Columns.Add("狀態", 160);
        DoubleBuffer(_renameList);
        _renameStatus = new Label { AutoSize = true, Margin = new Padding(0, 8, 12, 0) };
        _doRename = new Button { Text = "重新命名", AutoSize = true, Enabled = false };
        var renameBottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0), WrapContents = false };
        renameBottom.Controls.AddRange(new Control[] { _doRename, _renameStatus });
        var renameRight = new Panel { Dock = DockStyle.Fill };
        renameRight.Controls.Add(_renameList);
        renameRight.Controls.Add(renameBottom);
        _renamePage.Controls.Add(renameRight);
        _renamePage.Controls.Add(rules);

        // ───────── 重複的檔案 ─────────
        _keep = Combo("修改時間最早的", "修改時間最新的", "路徑最短的");
        _keep.Width = 140;
        _minKb = new NumericUpDown { Minimum = 0, Maximum = 10_000_000, Value = 0, Width = 90, ThousandsSeparator = true };
        _scan = new Button { Text = "開始找", AutoSize = true };
        _cancel = new Button { Text = "取消", AutoSize = true, Enabled = false };
        _progress = new ProgressBar { Width = 180, Height = 18, Margin = new Padding(10, 6, 0, 0), Visible = false };
        var dupTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(0, 0, 0, 6) };
        dupTop.Controls.AddRange(new Control[]
        {
            _scan, _cancel,
            new Label { Text = "忽略小於", AutoSize = true, Margin = new Padding(14, 7, 4, 0) }, _minKb,
            new Label { Text = "KB 的檔案", AutoSize = true, Margin = new Padding(4, 7, 14, 0) },
            new Label { Text = "每組保留", AutoSize = true, Margin = new Padding(0, 7, 4, 0) }, _keep,
            _progress,
        });

        _dupList = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, CheckBoxes = true, MultiSelect = false,
            ShowGroups = true,
        };
        _dupList.Columns.Add("名稱（勾 = 移走）", 230);
        _dupList.Columns.Add("所在資料夾", 220);
        _dupList.Columns.Add("大小", 80, HorizontalAlignment.Right);
        _dupList.Columns.Add("修改時間", 130);
        DoubleBuffer(_dupList);

        _picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = SystemColors.ControlLight };
        _text = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font("Consolas", 9F), BackColor = SystemColors.Window, Visible = false,
        };
        _info = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 64, Padding = new Padding(0, 4, 0, 0), ForeColor = SystemColors.ControlText };
        _open = new Button { Text = "用預設程式開啟", AutoSize = true, Enabled = false };
        _reveal = new Button { Text = "在檔案總管顯示", AutoSize = true, Enabled = false };
        var previewButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false };
        previewButtons.Controls.AddRange(new Control[] { _open, _reveal });
        var preview = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) };
        preview.Controls.Add(_picture);
        preview.Controls.Add(_text);
        preview.Controls.Add(_info);
        preview.Controls.Add(previewButtons);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 6 };
        split.Panel1.Controls.Add(_dupList);
        split.Panel2.Controls.Add(preview);

        _moveDup = new Button { Text = "把勾選的移到「重複的檔案」…", AutoSize = true, Enabled = false };
        _csv = new Button { Text = "匯出清單（CSV）…", AutoSize = true, Enabled = false };
        _dupStatus = new Label { AutoSize = true, Margin = new Padding(8, 8, 0, 0) };
        var dupBottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0), WrapContents = false };
        dupBottom.Controls.AddRange(new Control[] { _moveDup, _csv, _dupStatus });

        _dupPage.Controls.Add(split);
        _dupPage.Controls.Add(dupBottom);
        _dupPage.Controls.Add(dupTop);

        Controls.Add(_tabs);
        Controls.Add(top);
        ResumeLayout(true);
        Load += (_, _) => split.SplitterDistance = Math.Max(300, (int)(split.Width * 0.58));

        // ───────── 事件 ─────────
        _debounce = new System.Windows.Forms.Timer { Interval = 250 };
        _debounce.Tick += (_, _) => { _debounce.Stop(); RebuildPlan(); };
        void Changed(object? s, EventArgs e) { UpdateRuleFields(); _debounce.Stop(); _debounce.Start(); }
        foreach (var r in _modes) r.CheckedChanged += Changed;
        _prefix.TextChanged += Changed;
        _dateFormat.TextChanged += Changed;
        _digits.ValueChanged += Changed;
        _start.ValueChanged += Changed;
        _randomLength.ValueChanged += Changed;
        _sort.SelectedIndexChanged += Changed;
        _dateSource.SelectedIndexChanged += Changed;
        _descending.CheckedChanged += Changed;
        _lowerExt.CheckedChanged += Changed;
        _folder.TextChanged += (_, _) => FolderChanged();
        _recursive.CheckedChanged += (_, _) => FolderChanged();
        _browse.Click += (_, _) => Browse();
        _logs.Click += (_, _) => ShowLogs();
        _doRename.Click += async (_, _) => await DoRename();
        _renameList.RetrieveVirtualItem += (_, e) => e.Item = RenameRow(e.ItemIndex);

        _scan.Click += async (_, _) => await FindDuplicates();
        _cancel.Click += (_, _) => _dupCancel?.Cancel();
        _keep.SelectedIndexChanged += (_, _) => ApplyKeepRule();
        _dupList.ItemChecked += (_, _) => { if (!_checking) UpdateDupStatus(); };
        _dupList.SelectedIndexChanged += async (_, _) => await ShowPreview();
        _dupList.DoubleClick += (_, _) => OpenSelected();
        _open.Click += (_, _) => OpenSelected();
        _reveal.Click += (_, _) => RevealSelected();
        _moveDup.Click += async (_, _) => await MoveDuplicates();
        _csv.Click += (_, _) => ExportCsv();

        DragEnter += (_, e) => e.Effect = DroppedFolder(e) != null ? DragDropEffects.Link : DragDropEffects.None;
        DragDrop += (_, e) => { if (DroppedFolder(e) is { } d) _folder.Text = d; };
        FormClosing += (_, e) =>
        {
            // 正在改名、移動、復原時使用者不能關（紀錄每一步都會存，關機、結束程式時照常關）；找重複可以取消
            if (!_busy || e.CloseReason != CloseReason.UserClosing) return;
            _dupCancel?.Cancel();
            e.Cancel = true;
            MessageBox.Show(this, "還在處理中，等它做完再關。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        FormClosed += (_, _) =>
        {
            _dupCancel?.Cancel();
            _debounce.Dispose();
            SetPicture(null);
        };
        UpdateRuleFields();
        UpdateDupStatus();
    }

    /// <summary>打開哪個資料夾、哪一頁（從寵物選單、拖資料夾給寵物）。</summary>
    public void Open(string? folder, Page page)
    {
        if (!string.IsNullOrEmpty(folder) && !string.Equals(_folder.Text, folder, StringComparison.OrdinalIgnoreCase)) _folder.Text = folder;
        _tabs.SelectedTab = page == Page.Duplicates ? _dupPage : _renamePage;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && !_busy) { Close(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    // ───────── 資料夾 ─────────

    private string? Folder
    {
        get
        {
            var f = _folder.Text.Trim().Trim('"');
            return f.Length > 0 && Directory.Exists(f) ? Path.GetFullPath(f) : null;
        }
    }

    private void Browse()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "選擇要整理的資料夾", UseDescriptionForTitle = true, ShowNewFolderButton = false,
            InitialDirectory = Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _folder.Text = dlg.SelectedPath;
    }

    private static string? DroppedFolder(DragEventArgs e)
        => e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && Directory.Exists(paths[0]) ? paths[0] : null;

    private void FolderChanged()
    {
        _scannedKey = null;
        _files = new();
        ClearDuplicates();
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>需要時重新列出檔案（資料夾、子資料夾設定變了、改過名之後）。</summary>
    private async Task<List<FileEntry>?> Files(bool force = false)
    {
        var folder = Folder;
        if (folder == null) return null;
        var key = folder + "|" + _recursive.Checked;
        if (!force && key == _scannedKey) return _files;
        bool recursive = _recursive.Checked;
        var files = await Task.Run(() => FolderScan.List(folder, recursive));
        if (Folder != folder || _recursive.Checked != recursive) return null; // 等的時候又改了
        _files = files;
        _scannedKey = key;
        return files;
    }

    // ───────── 重新命名 ─────────

    private RenameRule Rule()
    {
        int mode = Array.FindIndex(_modes, r => r.Checked);
        return new RenameRule
        {
            Mode = ModeValues[Math.Max(0, mode)],
            Prefix = _prefix.Text,
            Digits = (int)_digits.Value,
            Start = (int)_start.Value,
            Sort = (RenameSort)Math.Max(0, _sort.SelectedIndex),
            Descending = _descending.Checked,
            DateSource = (DateSource)Math.Max(0, _dateSource.SelectedIndex),
            DateFormat = _dateFormat.Text,
            RandomLength = (int)_randomLength.Value,
            LowerExtension = _lowerExt.Checked,
        };
    }

    private void UpdateRuleFields()
    {
        var rule = Rule();
        _prefix.Enabled = rule.Mode is RenameMode.Random or RenameMode.Sequence or RenameMode.Date;
        _digits.Enabled = _start.Enabled = _sort.Enabled = _descending.Enabled = rule.UsesNumber;
        _dateSource.Enabled = _dateFormat.Enabled = rule.UsesDate;
        _randomLength.Enabled = rule.Mode == RenameMode.Random;
    }

    private async void RebuildPlan()
    {
        int version = ++_planVersion;
        var rule = Rule();
        var problems = rule.Problems();
        _ruleProblem.Text = string.Join(Environment.NewLine, problems);
        if (Folder == null)
        {
            SetPlan(new(), _folder.Text.Trim().Length == 0 ? "先選一個資料夾。" : "找不到這個資料夾。");
            return;
        }
        if (problems.Count > 0)
        {
            SetPlan(new(), "規則有問題（看左邊紅字）。");
            return;
        }
        _renameStatus.Text = "正在列出檔案…";
        List<FileEntry>? files;
        List<RenameItem> plan;
        try
        {
            files = await Files();
            if (files == null || version != _planVersion) return;
            _renameStatus.Text = rule.DateSource == DateSource.Taken && rule.UsesDate ? "正在讀照片的拍攝時間…" : "正在算新名稱…";
            plan = await Task.Run(() => RenamePlan.Build(files, rule));
        }
        catch (Exception ex)
        {
            Log.Error("整理檔案：算新名稱失敗", ex);
            if (version == _planVersion) SetPlan(new(), "算新名稱時出錯：" + ex.Message);
            return;
        }
        if (version != _planVersion || IsDisposed) return;
        SetPlan(plan, null);
    }

    private void SetPlan(List<RenameItem> plan, string? message)
    {
        _plan = plan;
        _planRoot = Folder;
        _renameList.VirtualListSize = plan.Count;
        _renameList.Invalidate();
        int will = plan.Count(x => x.WillRename), same = plan.Count(x => x.Problem == null && x.Unchanged), bad = plan.Count(x => x.Problem != null);
        _doRename.Enabled = !_busy && will > 0;
        _doRename.Text = will > 0 ? $"重新命名 {will:N0} 個檔案" : "重新命名";
        if (message != null) { _renameStatus.Text = message; return; }
        var sb = new StringBuilder(plan.Count == 0 ? "這個資料夾裡沒有檔案。" : $"共 {plan.Count:N0} 個檔案");
        if (same > 0) sb.Append($"，{same:N0} 個名稱不變");
        if (bad > 0) sb.Append($"，{bad:N0} 個不能改（看「狀態」）");
        if (Folder is { } f && _unsafe(f) is { } why) { sb.Append("。").Append(why); _doRename.Enabled = false; }
        _renameStatus.Text = sb.ToString();
    }

    private ListViewItem RenameRow(int i)
    {
        if (i < 0 || i >= _plan.Count) return new ListViewItem("");
        var x = _plan[i];
        var item = new ListViewItem(x.File.Name);
        item.SubItems.Add(x.Problem == null ? x.NewName : "");
        item.SubItems.Add(_planRoot is { } root ? FolderScan.Relative(root, x.File.Directory) : x.File.Directory);
        item.SubItems.Add(x.Problem ?? (x.Unchanged ? "名稱不變" : ""));
        if (x.Problem != null) item.ForeColor = Color.Firebrick;
        else if (x.Unchanged) item.ForeColor = SystemColors.GrayText;
        return item;
    }

    private async Task DoRename()
    {
        var folder = Folder;
        if (folder == null || _busy) return;
        if (_unsafe(folder) is { } why) { MessageBox.Show(this, why, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var plan = _plan;
        int will = plan.Count(x => x.WillRename);
        if (will == 0) return;
        var sample = string.Join(Environment.NewLine, plan.Where(x => x.WillRename).Take(3).Select(x => $"　{x.File.Name} → {x.NewName}"));
        var msg = $"要把「{Path.GetFileName(folder)}」{(_recursive.Checked ? "（含子資料夾）" : "")}裡的 {will:N0} 個檔案重新命名嗎？\n\n{sample}{(will > 3 ? "\n　…" : "")}\n\n之後可以按「紀錄與復原…」改回來。";
        if (MessageBox.Show(this, msg, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

        // 算完之後檔案可能變了：再算一次，和畫面上的不一樣就請使用者重看
        SetBusy(true, "正在重新命名…");
        Busy?.Invoke();
        try
        {
            var rule = Rule();
            bool recursive = _recursive.Checked;
            var (result, fresh, changed) = await Task.Run(() =>
            {
                var files = FolderScan.List(folder, recursive);
                var again = RenamePlan.Build(files, rule);
                bool same = rule.Mode != RenameMode.Random && again.Count == plan.Count
                            && again.Zip(plan).All(p => p.First.Source == p.Second.Source && p.First.NewName == p.Second.NewName);
                // 隨機的每次算都不一樣：用畫面上的計畫，但檔案要都還在
                if (rule.Mode == RenameMode.Random) same = files.Count == plan.Count && plan.All(x => File.Exists(x.Source));
                if (!same) return ((FileOpResult?)null, again, true);
                var log = new FileOpLog { Root = folder };
                var r = FileOps.Rename(plan, log, l => l.Save(_logDir));
                Log.Info($"整理檔案：重新命名 {r.Done}/{will} 個（{folder}）" + (r.Failed > 0 ? $"，{r.Failed} 個失敗" : ""));
                return (r, again, false);
            });
            if (changed)
            {
                MessageBox.Show(this, "資料夾裡的檔案剛剛有變動，新名稱重新算過了。請再看一次再按重新命名。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                _scannedKey = null;
                return;
            }
            ShowResult("重新命名", result!);
            Finished?.Invoke(result!.Done > 0);
        }
        catch (Exception ex)
        {
            Log.Error("整理檔案：重新命名失敗", ex);
            MessageBox.Show(this, "重新命名時出錯：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false, null);
            _scannedKey = null;
            ClearDuplicates();
            RebuildPlan();
        }
    }

    // ───────── 重複的檔案 ─────────

    private async Task FindDuplicates()
    {
        var folder = Folder;
        if (folder == null)
        {
            MessageBox.Show(this, "先選一個資料夾。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_busy) return;
        ClearDuplicates();
        _dupCancel = new CancellationTokenSource();
        var token = _dupCancel.Token;
        SetBusy(true, "正在列出檔案…");
        _cancel.Enabled = true;
        _progress.Visible = true;
        _progress.Value = 0;
        long minSize = Math.Max(1, (long)_minKb.Value * 1024);
        bool recursive = _recursive.Checked;
        var progress = new Progress<DuplicateProgress>(p =>
        {
            if (token.IsCancellationRequested || !_busy) return;
            _progress.Value = p.TotalBytes <= 0 ? 0 : (int)Math.Clamp(p.DoneBytes * 1000 / p.TotalBytes, 0, 1000);
            _dupStatus.Text = $"{p.Stage}：{p.DoneFiles:N0}／{p.TotalFiles:N0} 個檔案（{SizeText(p.DoneBytes)}／{SizeText(p.TotalBytes)}）";
        });
        _progress.Maximum = 1000;
        Busy?.Invoke();
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() =>
            {
                var files = FolderScan.List(folder, recursive, token);
                return DuplicateFinder.Find(files, minSize, progress, token);
            }, token);
            Log.Info($"整理檔案：找重複（{folder}）{result.Scanned:N0} 個檔案、{result.Groups.Count} 組、可省 {SizeText(result.Wasted)}，{sw.ElapsedMilliseconds} ms"
                     + (result.Errors.Count > 0 ? $"，{result.Errors.Count} 個讀不到" : ""));
            _dups = result;
            _dupRoot = folder;
            FillDuplicates();
            Finished?.Invoke(result.Groups.Count > 0);
        }
        catch (OperationCanceledException)
        {
            _dupStatus.Text = "取消了。";
        }
        catch (Exception ex)
        {
            Log.Error("整理檔案：找重複失敗", ex);
            _dupStatus.Text = "找重複時出錯：" + ex.Message;
        }
        finally
        {
            _cancel.Enabled = false;
            _progress.Visible = false;
            SetBusy(false, null);
            if (_dups != null) UpdateDupStatus();
        }
    }

    private void ClearDuplicates()
    {
        if (_busy) return;
        _dups = null;
        _dupRoot = null;
        _dupList.Items.Clear();
        _dupList.Groups.Clear();
        ShowNothing();
        UpdateDupStatus();
    }

    private void FillDuplicates()
    {
        if (_dups == null || _dupRoot == null) return;
        _checking = true;
        _dupList.BeginUpdate();
        try
        {
            _dupList.Items.Clear();
            _dupList.Groups.Clear();
            var keep = (KeepRule)Math.Max(0, _keep.SelectedIndex);
            for (int i = 0; i < _dups.Groups.Count; i++)
            {
                var g = _dups.Groups[i];
                var group = new ListViewGroup($"第 {i + 1} 組：{g.Files.Count} 個相同，每個 {SizeText(g.Size)}，可省 {SizeText(g.Wasted)}");
                _dupList.Groups.Add(group);
                var kept = DuplicateFinder.PickKeep(g, keep);
                foreach (var f in g.Files)
                {
                    var item = new ListViewItem(f.Name, group) { Tag = f, Checked = f != kept };
                    item.SubItems.Add(FolderScan.Relative(_dupRoot, f.Directory) is { Length: > 0 } rel ? rel : "（最上層）");
                    item.SubItems.Add(SizeText(f.Size));
                    item.SubItems.Add(f.Modified.ToString("yyyy/MM/dd HH:mm", CultureInfo.CurrentCulture));
                    _dupList.Items.Add(item);
                }
            }
        }
        finally
        {
            _dupList.EndUpdate();
            _checking = false;
        }
        if (_dupList.Items.Count > 0) _dupList.Items[0].Selected = true;
        UpdateDupStatus();
    }

    private void ApplyKeepRule()
    {
        if (_dups == null) return;
        var keep = (KeepRule)Math.Max(0, _keep.SelectedIndex);
        var kept = _dups.Groups.Select(g => DuplicateFinder.PickKeep(g, keep)).ToHashSet();
        _checking = true;
        _dupList.BeginUpdate();
        foreach (ListViewItem item in _dupList.Items)
            if (item.Tag is FileEntry f) item.Checked = !kept.Contains(f);
        _dupList.EndUpdate();
        _checking = false;
        UpdateDupStatus();
    }

    private HashSet<string> CheckedPaths()
        => _dupList.CheckedItems.Cast<ListViewItem>().Select(i => ((FileEntry)i.Tag!).Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void UpdateDupStatus()
    {
        if (_dups == null)
        {
            if (!_busy) _dupStatus.Text = Folder == null ? "先選一個資料夾，再按「開始找」。" : "按「開始找」比對內容（檔名不同也找得到）。";
            _moveDup.Enabled = _csv.Enabled = false;
            return;
        }
        var sel = _dupList.CheckedItems.Cast<ListViewItem>().Select(i => (FileEntry)i.Tag!).ToList();
        var sb = new StringBuilder();
        sb.Append(_dups.Groups.Count == 0
            ? $"比了 {_dups.Scanned:N0} 個檔案，沒有內容相同的。"
            : $"比了 {_dups.Scanned:N0} 個檔案：{_dups.Groups.Count:N0} 組相同，勾了 {sel.Count:N0} 個（{SizeText(sel.Sum(f => f.Size))}）");
        if (_dups.Errors.Count > 0) sb.Append($"。{_dups.Errors.Count} 個讀不到（被鎖住或沒權限）");
        _dupStatus.Text = sb.ToString();
        _moveDup.Enabled = !_busy && sel.Count > 0;
        _csv.Enabled = !_busy && _dups.Groups.Count > 0;
    }

    private async Task MoveDuplicates()
    {
        if (_dups == null || _dupRoot == null || _busy) return;
        var root = _dupRoot;
        if (_unsafe(root) is { } why) { MessageBox.Show(this, why, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var remove = CheckedPaths();
        if (DuplicateFinder.Problem(_dups.Groups, remove) is { } problem)
        {
            MessageBox.Show(this, problem + "。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var files = _dups.Groups.SelectMany(g => g.Files).Where(f => remove.Contains(f.Path)).ToList();
        var target = Path.Combine(root, FolderScan.DuplicatesFolder);
        var msg = $"要把勾選的 {files.Count:N0} 個檔案（{SizeText(files.Sum(f => f.Size))}）移到\n{target}\n嗎？\n\n"
                  + "不會刪除任何檔案，原本的子資料夾結構會保留。確定不要之後，可以自己刪掉那個資料夾；也可以按「紀錄與復原…」搬回來。";
        if (MessageBox.Show(this, msg, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        SetBusy(true, "正在移動…");
        try
        {
            var result = await Task.Run(() =>
            {
                // 比對之後檔案可能被改過：大小、修改時間不一樣的不動
                var stale = files.Where(f => !File.Exists(f.Path) || new FileInfo(f.Path) is var fi && (fi.Length != f.Size || fi.LastWriteTime != f.Modified))
                    .Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var moves = DuplicateFinder.PlanMoves(root, files.Select(f => f.Path).Where(p => !stale.Contains(p)));
                var log = new FileOpLog { Root = root };
                var r = FileOps.Move(moves, log, l => l.Save(_logDir));
                Log.Info($"整理檔案：移走重複的檔案 {r.Done}/{files.Count} 個（{root}）" + (stale.Count > 0 ? $"，{stale.Count} 個比對後被改過，沒有動" : ""));
                var errors = r.Errors.Concat(stale.Select(p => (p, "比對之後檔案被改過了，沒有動"))).ToList();
                return new FileOpResult(r.Done, errors);
            });
            ShowResult("移動", result);
            Finished?.Invoke(result.Done > 0);
            if (result.Done > 0 && MessageBox.Show(this, "要打開「重複的檔案」資料夾看看嗎？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Shell(target);
        }
        catch (Exception ex)
        {
            Log.Error("整理檔案：移走重複的檔案失敗", ex);
            MessageBox.Show(this, "移動時出錯：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false, null);
            _scannedKey = null;
            ClearDuplicates();
            RebuildPlan();
        }
    }

    private void ExportCsv()
    {
        if (_dups == null || _dups.Groups.Count == 0) return;
        using var dlg = new SaveFileDialog
        {
            Title = "匯出重複檔案清單", Filter = "CSV（Excel 打得開）|*.csv", FileName = $"重複的檔案-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var remove = CheckedPaths();
        try
        {
            File.WriteAllText(dlg.FileName, DuplicateFinder.Csv(_dups.Groups, p => !remove.Contains(p)), new UTF8Encoding(false));
            Log.Info($"整理檔案：匯出重複檔案清單 {dlg.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "存不了：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ───────── 預覽 ─────────

    private FileEntry? SelectedFile => _dupList.SelectedItems.Count > 0 ? _dupList.SelectedItems[0].Tag as FileEntry : null;

    private async Task ShowPreview()
    {
        int version = ++_previewVersion;
        var f = SelectedFile;
        _open.Enabled = _reveal.Enabled = f != null;
        if (f == null) { ShowNothing(); return; }
        _info.Text = $"{f.Name}\n{SizeText(f.Size)}（{f.Size:N0} 位元組）　修改 {f.Modified:yyyy/MM/dd HH:mm:ss}　建立 {f.Created:yyyy/MM/dd HH:mm:ss}\n{f.Path}";
        var kind = FilePreview.KindOf(f.Path, f.Size);
        if (kind == PreviewKind.Text)
        {
            var fallback = OutputLines.CodePage(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
            var text = await Task.Run(() => FilePreview.ReadText(f.Path, fallback));
            if (version != _previewVersion) return;
            if (text != null)
            {
                SetPicture(null);
                _text.Text = text;
                _text.Visible = true;
                _picture.Visible = false;
                return;
            }
            kind = PreviewKind.Shell;
        }
        Bitmap? bmp = null;
        if (kind == PreviewKind.Image)
            bmp = await Task.Run(() => LoadImage(f.Path));
        bmp ??= await ShellThumbnail.GetAsync(f.Path, 512);
        if (version != _previewVersion || IsDisposed) { bmp?.Dispose(); return; }
        _text.Visible = false;
        _picture.Visible = true;
        SetPicture(bmp);
    }

    private static Bitmap? LoadImage(string path)
    {
        try
        {
            using var ms = new MemoryStream(File.ReadAllBytes(path));
            using var img = Image.FromStream(ms);
            return new Bitmap(img);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
    }

    private void ShowNothing()
    {
        _previewVersion++;
        SetPicture(null);
        _text.Visible = false;
        _picture.Visible = true;
        _info.Text = "";
        _open.Enabled = _reveal.Enabled = false;
    }

    private void SetPicture(Image? img)
    {
        var old = _picture.Image;
        _picture.Image = img;
        old?.Dispose();
    }

    private void OpenSelected()
    {
        if (SelectedFile is { } f) Shell(f.Path);
    }

    private void RevealSelected()
    {
        if (SelectedFile is not { } f) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{f.Path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("開啟檔案位置失敗：" + ex.Message); }
    }

    private static void Shell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"開啟 {path} 失敗：{ex.Message}"); }
    }

    // ───────── 紀錄與復原 ─────────

    private void ShowLogs()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        var logs = FileOpLog.List(_logDir, 15);
        if (logs.Count == 0) menu.Items.Add(new ToolStripMenuItem("（還沒有紀錄）") { Enabled = false });
        else menu.Items.Add(new ToolStripMenuItem("點一筆復原：") { Enabled = false });
        foreach (var l in logs)
        {
            var log = l;
            var mi = new ToolStripMenuItem(log.Describe()) { Enabled = !log.Undone && log.Entries.Any(e => e.Done || e.Temp != null) && !_busy };
            mi.Click += async (_, _) => await Undo(log);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("打開紀錄資料夾", null, (_, _) => { Directory.CreateDirectory(_logDir); Shell(_logDir); });
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_logs, new Point(0, _logs.Height));
    }

    private async Task Undo(FileOpLog log)
    {
        int n = log.Entries.Count(e => e.Done || e.Temp != null);
        var what = log.Kind == FileOpLog.MoveKind ? "搬回原本的地方" : "改回原本的名字";
        if (MessageBox.Show(this, $"要把這次的 {n:N0} 個檔案{what}嗎？\n\n{log.Describe()}", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        SetBusy(true, "正在復原…");
        try
        {
            var result = await Task.Run(() => FileOps.Undo(log, l => l.Save(_logDir)));
            Log.Info($"整理檔案：復原 {result.Done}/{n} 個（{log.FilePath}）" + (result.Failed > 0 ? $"，{result.Failed} 個失敗" : ""));
            ShowResult("復原", result);
        }
        catch (Exception ex)
        {
            Log.Error("整理檔案：復原失敗", ex);
            MessageBox.Show(this, "復原時出錯：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false, null);
            _scannedKey = null;
            ClearDuplicates();
            RebuildPlan();
        }
    }

    // ───────── 小工具 ─────────

    private void ShowResult(string what, FileOpResult r)
    {
        if (r.Failed == 0) return;
        var list = string.Join("\n", r.Errors.Take(15).Select(e => $"・{Path.GetFileName(e.Path)}：{e.Error}"));
        MessageBox.Show(this, $"{what}了 {r.Done:N0} 個，{r.Failed:N0} 個沒有做：\n\n{list}{(r.Failed > 15 ? "\n…（完整的在紀錄裡）" : "")}",
            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void SetBusy(bool busy, string? message)
    {
        _busy = busy;
        _folder.Enabled = _browse.Enabled = _recursive.Enabled = _scan.Enabled = !busy;
        _tabs.Enabled = true;
        foreach (var r in _modes) r.Enabled = !busy;
        if (busy)
        {
            _doRename.Enabled = _moveDup.Enabled = _csv.Enabled = false;
            if (message != null) { _renameStatus.Text = message; _dupStatus.Text = message; }
            UseWaitCursor = false;
        }
        else
        {
            UpdateDupStatus();
            _doRename.Enabled = _plan.Any(x => x.WillRename) && (Folder is not { } f || _unsafe(f) == null);
        }
    }

    private static string SizeText(long bytes) => bytes < 1024 ? $"{bytes} B" : MemoryText.Size(bytes);

    private static Label Heading(string text)
        => new() { Text = text, AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont ?? Control.DefaultFont, FontStyle.Bold), Margin = new Padding(0, 10, 0, 3) };

    private static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
        p.Controls.AddRange(controls);
        return p;
    }

    private static void DoubleBuffer(Control c)
        => typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(c, true);
}

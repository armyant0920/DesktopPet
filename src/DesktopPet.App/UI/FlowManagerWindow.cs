using DesktopPet.Core.Features.Flows;

namespace DesktopPet.App.UI;

/// <summary>
/// 管理流程：所有流程一覽（什麼時候開始、交給誰、上次的結果），新增、修改、複製、停用、執行、匯入匯出。
/// 流程集中存在 flows.json，不屬於哪一隻寵物；「交給」只是偏好，也可以從寵物的「交給我做」叫任何一隻做。
/// </summary>
internal sealed class FlowManagerWindow : Form
{
    public sealed class Actions
    {
        public required Func<IReadOnlyList<FlowDefinition>> Flows;
        /// <summary>開始的條件、交給誰、狀態、是不是正在跑。</summary>
        public required Func<FlowDefinition, (string Trigger, string Pet, string Status, bool Running)> Line;
        public required Action Add;
        public required Action<FlowDefinition> Edit, Duplicate, Delete, Toggle, Run, Reset;
        public required Action<IReadOnlyList<FlowDefinition>> Export;
        public required Action Import, OpenLog, OpenScripts, ChooseScripts;
        public required Func<string> ScriptsFolder;
        /// <summary>這個流程有負責的寵物（正在做的、住在它資料夾裡的管家、指定的那種）。</summary>
        public required Func<FlowDefinition, bool> HasPet;
        /// <summary>叫負責的寵物出來：住在資料夾裡的就打開那個資料夾。</summary>
        public required Action<FlowDefinition> FindPet;
    }

    private readonly Actions _a;
    private readonly ListView _list;
    private readonly Button _edit, _copy, _delete, _toggle, _run, _reset, _export, _findPet;
    private readonly Label _scripts;
    private readonly System.Windows.Forms.Timer _timer;

    public FlowManagerWindow(Actions actions)
    {
        _a = actions;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "流程";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(860, 460);
        MinimumSize = new Size(640, 320);
        ShowInTaskbar = true;
        Padding = new Padding(10);

        var intro = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 8), MaximumSize = new Size(830, 0),
            Text = "寵物負責「什麼時候開始」，照順序執行你的腳本、程式或 API，再告訴你結果。"
                + "流程不屬於哪一隻寵物：右鍵任何一隻 →「工作」→「交給我做」就能叫牠現在做；把檔案拖給寵物可以交給「拖檔案給寵物」的流程。",
        };

        _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true,
        };
        _list.Columns.Add("名稱", 170);
        _list.Columns.Add("開始", 190);
        _list.Columns.Add("交給", 90);
        _list.Columns.Add("狀態", 380);
        _list.DoubleClick += (_, _) =>
        {
            if (Selected is not { } f) return;
            // 在「交給」那一格上按兩下：叫負責的寵物出來；其他地方：修改
            var at = _list.PointToClient(Cursor.Position);
            if (_list.HitTest(at) is { Item: not null, SubItem: { } cell } hit && hit.Item.SubItems.IndexOf(cell) == 2 && _a.HasPet(f)) _a.FindPet(f);
            else _a.Edit(f);
        };
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete && Selected is { } f) _a.Delete(f);
            else if (e.KeyCode == Keys.Enter && Selected is { } g) _a.Edit(g);
        };

        var side = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(8, 0, 0, 0) };
        Button B(string text, Action onClick)
        {
            var b = new Button { Text = text, Width = 120, Height = 28, Margin = new Padding(0, 0, 0, 4) };
            b.Click += (_, _) =>
            {
                try { onClick(); }
                catch (Exception ex) { Log.Error("流程視窗：" + text, ex); }
            };
            side.Controls.Add(b);
            return b;
        }
        B("新增…", () => _a.Add());
        _edit = B("修改…", () => { if (Selected is { } f) _a.Edit(f); });
        _copy = B("複製一份", () => { if (Selected is { } f) _a.Duplicate(f); });
        _run = B("現在執行", () => { if (Selected is { } f) _a.Run(f); RefreshList(); });
        _findPet = B("叫寵物出來", () => { if (Selected is { } f) _a.FindPet(f); });
        _toggle = B("停用", () => { if (Selected is { } f) _a.Toggle(f); });
        _reset = B("重設…", () => { if (Selected is { } f) _a.Reset(f); RefreshList(); });
        _delete = B("刪除…", () => { if (Selected is { } f) _a.Delete(f); });
        side.Controls.Add(new Label { Height = 8, Width = 10 });
        B("匯入…", () => _a.Import());
        _export = B("匯出…", () =>
        {
            var chosen = SelectedAll;
            _a.Export(chosen.Count > 0 ? chosen : _a.Flows());
        });
        B("執行紀錄", () => _a.OpenLog());

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        _scripts = new Label { AutoSize = true, Padding = new Padding(0, 6, 8, 0) };
        var openScripts = new LinkLabel { Text = "打開", AutoSize = true, Padding = new Padding(0, 6, 4, 0) };
        openScripts.LinkClicked += (_, _) => _a.OpenScripts();
        var chooseScripts = new LinkLabel { Text = "換一個資料夾…", AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        chooseScripts.LinkClicked += (_, _) => { _a.ChooseScripts(); RefreshList(); };
        bottom.Controls.AddRange(new Control[] { _scripts, openScripts, chooseScripts });

        Controls.Add(_list);
        Controls.Add(side);
        Controls.Add(bottom);
        Controls.Add(intro);
        ResumeLayout(true);

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => RefreshList();
        _timer.Start();
        FormClosed += (_, _) => _timer.Dispose();
        RefreshList();
    }

    private FlowDefinition? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as FlowDefinition : null;

    private List<FlowDefinition> SelectedAll => _list.SelectedItems.Cast<ListViewItem>().Select(i => (FlowDefinition)i.Tag!).ToList();

    /// <summary>重新整理清單（保留選取；內容沒變的格子不重畫）。</summary>
    public void RefreshList()
    {
        if (IsDisposed) return;
        var flows = _a.Flows();
        var selected = SelectedAll.Select(f => f.Id).ToHashSet();
        _list.BeginUpdate();
        try
        {
            while (_list.Items.Count > flows.Count) _list.Items.RemoveAt(_list.Items.Count - 1);
            for (int i = 0; i < flows.Count; i++)
            {
                var f = flows[i];
                var (trigger, pet, status, running) = _a.Line(f);
                var name = (running ? "▶ " : !f.Enabled ? "⏸ " : "") + f.Name;
                var cells = new[] { name, trigger, pet, status };
                ListViewItem item;
                if (i < _list.Items.Count) item = _list.Items[i];
                else
                {
                    item = new ListViewItem(cells);
                    _list.Items.Add(item);
                }
                for (int c = 0; c < cells.Length; c++)
                    if (item.SubItems[c].Text != cells[c]) item.SubItems[c].Text = cells[c];
                item.Tag = f;
                item.ForeColor = f.Enabled ? SystemColors.WindowText : SystemColors.GrayText;
                bool sel = selected.Contains(f.Id);
                if (item.Selected != sel) item.Selected = sel;
            }
        }
        finally { _list.EndUpdate(); }
        _scripts.Text = "腳本資料夾：" + _a.ScriptsFolder();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var f = Selected;
        foreach (var b in new[] { _edit, _copy, _delete, _toggle, _run, _reset }) b.Enabled = f != null;
        _export.Enabled = _list.Items.Count > 0;
        _findPet.Enabled = f != null && _a.HasPet(f);
        if (f == null) return;
        _toggle.Text = f.Enabled ? "停用" : "啟用";
        var running = _a.Line(f).Running;
        _run.Text = running ? "停止" : f.Trigger.Kind == FlowTriggerKind.Files ? "選檔案執行…" : "現在執行";
    }
}

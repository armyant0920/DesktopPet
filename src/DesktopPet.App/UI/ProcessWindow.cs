using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.Core.Features.Memory;

namespace DesktopPet.App.UI;

/// <summary>
/// 程式與連接埠：比工作管理員好找的行程清單。
/// <list type="bullet">
/// <item>搜尋：名稱、PID、視窗標題、命令列、連接埠（打 <c>5000</c> 就找到占用 5000 的程式）；篩選我的程式／有開連接埠的／全部</item>
/// <item>畫面不跳：滑鼠在清單上、選了東西、按了暫停時順序不動，只更新數字；結束的變灰、新的接在最後（<see cref="StableOrder"/>）</item>
/// <item>強制結束（可以連子行程一起）：確認一次就結束；Windows 本身要用的、別的使用者的不能結束（<see cref="EndPolicy"/>）</item>
/// </list>
/// 讀 Windows 在背景執行緒（<see cref="ProcessMemory.Snapshot"/>），每 2 秒一次。
/// </summary>
internal sealed class ProcessWindow : Form
{
    /// <summary>結束了幾個行程之後（App 寫紀錄、寵物反應）。</summary>
    public event Action<IReadOnlyList<ProcessSample>, int>? Killed;

    private readonly TextBox _search;
    private readonly ComboBox _filter;
    private readonly CheckBox _pause;
    private readonly Label _status;
    private readonly ListView _list;
    private readonly TextBox _detail;
    private readonly Button _kill, _killTree, _open;
    private readonly ContextMenuStrip _menu;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly StableOrder _order = new();
    private readonly int _self = Environment.ProcessId;

    private List<ProcessSample> _all = new();
    private HashSet<(int, long)> _alive = new();
    private bool _scanning, _closed;
    private DateTime _scannedAt;
    private int _sortColumn = 2;
    private bool _sortDescending = true;
    private string? _note;
    private DateTime _noteAt;

    private const int ColName = 0, ColPid = 1, ColMemory = 2, ColPorts = 3, ColTitle = 4, ColCommand = 5;

    public ProcessWindow()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "程式與連接埠";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1040, 600);
        MinimumSize = new Size(640, 360);
        ShowInTaskbar = true;
        KeyPreview = true;
        Padding = new Padding(10);

        _search = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "搜尋名稱、PID、視窗標題、命令列或連接埠（例如 5000、:8080、chrome）", Margin = new Padding(0, 0, 8, 0) };
        _filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(0, 0, 8, 0) };
        _filter.Items.AddRange(new object[] { "我的程式", "有開連接埠的", "全部（含系統）" });
        _filter.SelectedIndex = 0;
        _pause = new CheckBox { Text = "暫停更新", AutoSize = true, Margin = new Padding(0, 3, 0, 0) };

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_search, 0, 0);
        top.Controls.Add(_filter, 1, 0);
        top.Controls.Add(_pause, 2, 0);

        _status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 26, TextAlign = ContentAlignment.MiddleLeft, ForeColor = SystemColors.GrayText };

        _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true,
            VirtualMode = true, GridLines = false,
        };
        _list.Columns.Add("名稱", 170);
        _list.Columns.Add("PID", 64, HorizontalAlignment.Right);
        _list.Columns.Add("記憶體", 86, HorizontalAlignment.Right);
        _list.Columns.Add("連接埠", 150);
        _list.Columns.Add("視窗標題", 230);
        _list.Columns.Add("命令列", 600);
        // 減少閃爍
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(_list, true);

        _detail = new TextBox
        {
            Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, Height = 78, ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window, Font = new Font("Consolas", 9F), WordWrap = true,
        };

        _kill = new Button { Text = "強制結束（Del）", AutoSize = true, Enabled = false };
        _killTree = new Button { Text = "連子行程一起結束", AutoSize = true, Enabled = false };
        _open = new Button { Text = "開啟檔案位置", AutoSize = true, Enabled = false };
        var hint = new Label
        {
            AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(12, 8, 0, 0),
            Text = "滑鼠在清單上、選了東西時順序不動（Esc 取消選取）。記憶體是私人工作集，和工作管理員「詳細資料」一樣。",
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0), WrapContents = false };
        buttons.Controls.AddRange(new Control[] { _kill, _killTree, _open, hint });

        Controls.Add(_list);
        Controls.Add(_detail);
        Controls.Add(buttons);
        Controls.Add(_status);
        Controls.Add(top);

        _menu = new ContextMenuStrip();
        _menu.Items.Add("強制結束", null, (_, _) => KillSelected(tree: false));
        _menu.Items.Add("連子行程一起結束", null, (_, _) => KillSelected(tree: true));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("複製 PID", null, (_, _) => CopySelected(p => p.Pid.ToString()));
        _menu.Items.Add("複製命令列", null, (_, _) => CopySelected(p => p.CommandLine ?? p.Path ?? p.Name));
        _menu.Items.Add("複製連接埠", null, (_, _) => CopySelected(p => string.Join(" ", p.Ports.Select(u => u.ToString()))));
        _menu.Items.Add("開啟檔案位置", null, (_, _) => OpenLocation());
        _menu.Items.Add("搜尋同一個程式", null, (_, _) => { if (Selected().FirstOrDefault() is { } p) SetSearch(p.Name + ".exe"); });
        _list.ContextMenuStrip = _menu;
        _menu.Opening += (_, e) => { if (Selected().Count == 0) e.Cancel = true; else UpdateMenu(); };

        _list.RetrieveVirtualItem += (_, e) => e.Item = ItemAt(e.ItemIndex);
        _list.SelectedIndexChanged += (_, _) => SelectionChanged();
        _list.VirtualItemsSelectionRangeChanged += (_, _) => SelectionChanged();
        _list.ColumnClick += (_, e) =>
        {
            if (_sortColumn == e.Column) _sortDescending = !_sortDescending;
            else
            {
                _sortColumn = e.Column;
                _sortDescending = e.Column == ColMemory;
            }
            ClearSelection();
            Apply(frozen: false);
        };
        _list.DoubleClick += (_, _) => OpenLocation();
        _search.TextChanged += (_, _) => { ClearSelection(); Apply(frozen: false); };
        _filter.SelectedIndexChanged += (_, _) => { ClearSelection(); Apply(frozen: false); };
        _pause.CheckedChanged += (_, _) => { if (!_pause.Checked) Apply(frozen: Frozen()); UpdateStatus(); };
        _kill.Click += (_, _) => KillSelected(tree: false);
        _killTree.Click += (_, _) => KillSelected(tree: true);
        _open.Click += (_, _) => OpenLocation();

        _timer = new System.Windows.Forms.Timer { Interval = 500 };
        _timer.Tick += (_, _) => Tick();
        ResumeLayout(true);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
        Scan();
        _search.Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closed = true;
        _timer.Stop();
        _timer.Dispose();
        base.OnFormClosed(e);
    }

    /// <summary>從外面打開時帶入搜尋（例如面板上點了某個程式）。</summary>
    public void SetSearch(string? text)
    {
        if (text != null)
        {
            if (_filter.SelectedIndex == 0 && _all.Any(p => !p.Mine && ProcessQuery.Parse(text).Matches(p))) _filter.SelectedIndex = 2;
            _search.Text = text;
            _search.SelectAll();
        }
        _search.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.F:
                _search.Focus();
                _search.SelectAll();
                return true;
            case Keys.F5:
                ClearSelection();
                Apply(frozen: false);
                Scan();
                return true;
            case Keys.Delete when _list.Focused:
                KillSelected(tree: false);
                return true;
            case Keys.Escape when _list.Focused && _list.SelectedIndices.Count > 0:
                ClearSelection();
                Apply(frozen: Frozen());
                return true;
            case Keys.Escape when _search.Focused && _search.TextLength > 0:
                _search.Clear();
                return true;
            case Keys.Down when _search.Focused && _list.VirtualListSize > 0:
                _list.Focus();
                _list.SelectedIndices.Clear();
                _list.SelectedIndices.Add(0);
                _list.FocusedItem = _list.Items[0];
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ───────── 讀取 ─────────

    private void Tick()
    {
        if (_closed) return;
        if (!_pause.Checked && DateTime.Now - _scannedAt >= TimeSpan.FromSeconds(2)) Scan();
        UpdateStatus();
    }

    private void Scan()
    {
        if (_scanning || _closed) return;
        _scanning = true;
        _scannedAt = DateTime.Now;
        Task.Run(() =>
        {
            List<ProcessSample>? list = null;
            try { list = ProcessMemory.Snapshot(details: true); }
            catch (Exception ex) { Log.Error("程式與連接埠：讀取行程", ex); }
            try
            {
                BeginInvoke(() =>
                {
                    _scanning = false;
                    if (_closed || list == null) return;
                    _all = list;
                    _alive = list.Select(p => (p.Pid, p.Started)).ToHashSet();
                    if (!_pause.Checked) Apply(frozen: Frozen());
                });
            }
            catch (InvalidOperationException) { /* 視窗關掉了 */ }
        });
    }

    private ProcessFilter Filter => _filter.SelectedIndex switch { 1 => ProcessFilter.Ports, 2 => ProcessFilter.All, _ => ProcessFilter.Mine };

    /// <summary>順序不動的時候：暫停、選了東西、滑鼠在清單上、右鍵選單開著。</summary>
    private bool Frozen()
        => _pause.Checked || _list.SelectedIndices.Count > 0 || _menu.Visible
           || Visible && WindowState != FormWindowState.Minimized && _list.ClientRectangle.Contains(_list.PointToClient(Control.MousePosition));

    private void Apply(bool frozen)
    {
        var visible = ProcessQuery.Apply(_all, Filter, ProcessQuery.Parse(_search.Text));
        _order.Update(visible, Compare, frozen);
        if (_list.VirtualListSize != _order.Rows.Count)
        {
            // 縮短清單之前先清掉超出範圍的選取
            if (_order.Rows.Count < _list.VirtualListSize) ClearSelection();
            _list.VirtualListSize = _order.Rows.Count;
        }
        _list.Invalidate();
        SelectionChanged();
        UpdateStatus();
    }

    private int Compare(ProcessSample a, ProcessSample b)
    {
        int c = _sortColumn switch
        {
            ColPid => a.Pid.CompareTo(b.Pid),
            ColMemory => a.Bytes.CompareTo(b.Bytes),
            ColPorts => (a.Ports.Count > 0 ? a.Ports[0].Port : int.MaxValue).CompareTo(b.Ports.Count > 0 ? b.Ports[0].Port : int.MaxValue),
            ColTitle => string.Compare(a.WindowTitle ?? "\uffff", b.WindowTitle ?? "\uffff", StringComparison.CurrentCultureIgnoreCase),
            ColCommand => string.Compare(a.CommandLine ?? "\uffff", b.CommandLine ?? "\uffff", StringComparison.OrdinalIgnoreCase),
            _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        };
        if (_sortDescending) c = -c;
        return c != 0 ? c : a.Pid.CompareTo(b.Pid);
    }

    // ───────── 顯示 ─────────

    private ListViewItem ItemAt(int index)
    {
        if (index < 0 || index >= _order.Rows.Count) return new ListViewItem(new[] { "", "", "", "", "", "" });
        var row = _order.Rows[index];
        var p = row.Sample;
        bool gone = row.Gone && !_alive.Contains(row.Key);
        var item = new ListViewItem(new[]
        {
            p.Name + (gone ? "（已結束）" : ""),
            p.Pid.ToString(),
            (p.Exact ? "" : "約 ") + MemoryText.Size(p.Bytes),
            string.Join("、", p.Ports.Select(u => (u.Protocol == "UDP" ? "UDP " : "") + u.Port).Distinct()),
            p.WindowTitle ?? "",
            p.CommandLine ?? p.Path ?? "",
        });
        if (gone) item.ForeColor = SystemColors.GrayText;
        else if (!EndPolicy.CanEnd(p, _self)) item.ForeColor = Color.FromArgb(110, 110, 110);
        return item;
    }

    private List<ProcessSample> Selected()
    {
        var list = new List<ProcessSample>();
        foreach (int i in _list.SelectedIndices)
            if (i >= 0 && i < _order.Rows.Count && _alive.Contains(_order.Rows[i].Key)) list.Add(_order.Rows[i].Sample);
        return list;
    }

    private void ClearSelection()
    {
        if (_list.SelectedIndices.Count > 0) _list.SelectedIndices.Clear();
    }

    private void SelectionChanged()
    {
        var sel = Selected();
        _kill.Enabled = _killTree.Enabled = sel.Any(p => EndPolicy.CanEnd(p, _self));
        _open.Enabled = sel.Count == 1 && sel[0].Path != null;
        if (sel.Count != 1)
        {
            var text = sel.Count == 0 ? "選一個行程看詳細資料。右鍵可以複製 PID、命令列、連接埠。" : $"選了 {sel.Count} 個行程，共 {MemoryText.Size(sel.Sum(p => p.Bytes))}";
            if (_detail.Text != text) _detail.Text = text;
            return;
        }
        var p = sel[0];
        var children = ProcessFamily.Descendants(_all, p.Pid);
        var parent = _all.FirstOrDefault(x => x.Pid == p.ParentPid && (x.Started == 0 || p.Started == 0 || x.Started <= p.Started));
        var lines = new List<string>
        {
            $"{p.Description ?? p.Name}　PID {p.Pid}　{(p.Exact ? "" : "約 ")}{MemoryText.Size(p.Bytes)}"
                + (parent != null ? $"　上層：{parent.Name}（{parent.Pid}）" : "")
                + (children.Count > 0 ? $"　子行程 {children.Count} 個（{MemoryText.Size(children.Sum(c => c.Bytes))}）" : "")
                + (EndPolicy.WhyNot(p, _self) is { } why ? $"　不能結束：{why}" : ""),
        };
        if (p.Ports.Count > 0) lines.Add("連接埠：" + string.Join("、", p.Ports.Select(u => u.ToString())));
        lines.Add("命令列：" + (p.CommandLine ?? p.Path ?? "（讀不到）"));
        var detail = string.Join("\r\n", lines);
        if (_detail.Text != detail) _detail.Text = detail;
    }

    private void UpdateStatus()
    {
        var parts = new List<string>();
        if (ProcessMemory.Status() is { } s) parts.Add($"記憶體 已用 {MemoryText.Size(s.Used)} / {MemoryText.Size(s.Total)}（{MemoryText.Percent(s.Percent)}）");
        parts.Add($"顯示 {_order.Rows.Count(r => _alive.Contains(r.Key))} / {_all.Count} 個行程");
        if (_pause.Checked) parts.Add("⏸ 已暫停更新");
        else if (Frozen()) parts.Add(_list.SelectedIndices.Count > 0 ? "已選取：順序不動（Esc 取消選取）" : "滑鼠在清單上：順序不動");
        if (_note != null && DateTime.Now - _noteAt < TimeSpan.FromSeconds(20)) parts.Add(_note);
        var text = string.Join("　・　", parts);
        if (_status.Text != text) _status.Text = text;
    }

    private void UpdateMenu()
    {
        var sel = Selected();
        bool can = sel.Any(p => EndPolicy.CanEnd(p, _self));
        _menu.Items[0].Enabled = _menu.Items[1].Enabled = can;
        _menu.Items[6].Enabled = sel.Count == 1 && sel[0].Path != null;
    }

    // ───────── 動作 ─────────

    private void KillSelected(bool tree)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var targets = new List<ProcessSample>();
        var seen = new HashSet<int>();
        foreach (var p in sel)
        {
            if (tree)
                foreach (var c in ProcessFamily.Descendants(_all, p.Pid))
                    if (seen.Add(c.Pid)) targets.Add(c);
            if (seen.Add(p.Pid)) targets.Add(p);
        }
        var ok = targets.Where(p => EndPolicy.CanEnd(p, _self)).ToList();
        var blocked = targets.Where(p => !EndPolicy.CanEnd(p, _self)).ToList();
        if (ok.Count == 0)
        {
            MessageBox.Show(this, "這些不能結束：\n\n" + Describe(blocked, why: true), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var msg = $"強制結束這 {ok.Count} 個行程？大約空出 {MemoryText.Size(ok.Sum(p => p.Bytes))}。\n\n{Describe(ok, why: false)}\n\n沒存檔的東西會不見。";
        if (blocked.Count > 0) msg += $"\n\n下面這些會略過：\n{Describe(blocked, why: true)}";
        if (MessageBox.Show(this, msg, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) != DialogResult.OK) return;

        int killed = ProcessMemory.Kill(ok);
        _note = killed == ok.Count ? $"結束了 {killed} 個行程" : $"結束了 {killed} / {ok.Count} 個行程（其他已經結束或沒有權限）";
        _noteAt = DateTime.Now;
        Killed?.Invoke(ok, killed);
        ClearSelection();
        _scanning = false;
        Scan();
    }

    private static string Describe(List<ProcessSample> list, bool why)
    {
        var lines = list.Take(12).Select(p => $"・{p.Name}（{p.Pid}）{MemoryText.Size(p.Bytes)}"
            + (p.WindowTitle != null ? $"　{Short(p.WindowTitle, 40)}" : "")
            + (why && EndPolicy.WhyNot(p, Environment.ProcessId) is { } w ? $"：{w}" : ""));
        return string.Join("\n", lines) + (list.Count > 12 ? $"\n…還有 {list.Count - 12} 個" : "");
    }

    private static string Short(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private void CopySelected(Func<ProcessSample, string> pick)
    {
        var text = string.Join(Environment.NewLine, Selected().Select(pick).Where(t => t.Length > 0));
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (Exception ex) { Log.Warn("複製失敗：" + ex.Message); }
    }

    private void OpenLocation()
    {
        if (Selected() is not [{ Path: { } path }]) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("開啟檔案位置失敗：" + ex.Message); }
    }
}

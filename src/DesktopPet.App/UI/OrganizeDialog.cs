using DesktopPet.App.Platform;
using DesktopPet.Core.Features;

namespace DesktopPet.App.UI;

/// <summary>
/// 整理桌面的預覽：列出每個檔案會被移到哪裡，使用者可以取消勾選不想動的項目。
/// 按「開始整理」才會真的搬移。
/// </summary>
internal sealed class OrganizeDialog : Form
{
    private readonly Func<OrganizeOptions, List<PlannedMove>> _planner;
    private readonly string _targetRoot;
    private readonly string _scope;
    private readonly CheckBox _folders, _shortcuts;
    private readonly ListView _list;
    private readonly Label _summary, _empty;
    private readonly Button _start;
    private readonly ShellIcons _icons;
    private bool _filling;

    /// <summary>使用者按了「開始整理」：要搬的項目與當時的選項。</summary>
    public event Action<List<PlannedMove>, OrganizeOptions>? Confirmed;

    /// <param name="scope">顯示用的範圍名稱（「桌面」或「「文件」」）。</param>
    public OrganizeDialog(string sourceFolder, string targetRoot, bool includeFolders, bool includeShortcuts,
        Func<OrganizeOptions, List<PlannedMove>> planner, string scope = "桌面")
    {
        _planner = planner;
        _targetRoot = targetRoot;
        _scope = scope;
        bool inPlace = string.Equals(Path.GetFullPath(sourceFolder).TrimEnd('\\', '/'), Path.GetFullPath(targetRoot).TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "整理" + scope;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        MinimizeBox = false;
        ClientSize = new Size(640, 480);
        MinimumSize = new Size(480, 360);
        Padding = new Padding(10);

        var intro = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 58,
            Text = (inPlace
                    ? $"會把{scope}裡的檔案依類型放進同一個資料夾裡的分類資料夾：\n{targetRoot}\\（分類）\n"
                    : $"會把「{sourceFolder}」上的檔案依類型移到：\n{targetRoot}\\（分類）\n")
                + "不會刪除任何檔案；同名的檔案會自動改名。整理完可以從選單「復原上次整理」放回原位。",
        };
        var options = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        _folders = new CheckBox { Text = "也整理資料夾", AutoSize = true, Checked = includeFolders };
        _shortcuts = new CheckBox { Text = "也整理捷徑（.lnk）", AutoSize = true, Checked = includeShortcuts };
        var all = new LinkLabel { Text = "全選", AutoSize = true, Padding = new Padding(16, 4, 0, 0) };
        var none = new LinkLabel { Text = "全不選", AutoSize = true, Padding = new Padding(6, 4, 0, 0) };
        options.Controls.AddRange(new Control[] { _folders, _shortcuts, all, none });

        _icons = new ShellIcons(LogicalToDeviceUnits(16));
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            SmallImageList = _icons.List,
            ShowGroups = true,
        };
        _list.Columns.Add("檔案", 330);
        _list.Columns.Add("移到", 250);
        _empty = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = $"{scope}已經很整齊了！沒有需要整理的檔案。",
            Visible = false,
        };

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(0, 8, 0, 0) };
        _start = new Button { Text = "開始整理", AutoSize = true, Dock = DockStyle.Right, MinimumSize = new Size(100, 30) };
        var cancel = new Button { Text = "取消", AutoSize = true, Dock = DockStyle.Right, MinimumSize = new Size(80, 30), DialogResult = DialogResult.Cancel };
        var gap = new Panel { Dock = DockStyle.Right, Width = 8 };
        _summary = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        bottom.Controls.Add(_summary);
        bottom.Controls.Add(_start);
        bottom.Controls.Add(gap);
        bottom.Controls.Add(cancel);

        Controls.Add(_list);
        Controls.Add(_empty);
        Controls.Add(options);
        Controls.Add(intro);
        Controls.Add(bottom);
        AcceptButton = _start;
        CancelButton = cancel;
        ResumeLayout(false);
        PerformLayout();

        _folders.CheckedChanged += (_, _) => Replan();
        _shortcuts.CheckedChanged += (_, _) => Replan();
        all.LinkClicked += (_, _) => SetAll(true);
        none.LinkClicked += (_, _) => SetAll(false);
        _list.ItemChecked += (_, _) => { if (!_filling) UpdateSummary(); };
        _start.Click += (_, _) => Start();
        cancel.Click += (_, _) => Close();
        Replan();
    }

    public bool IncludeFolders => _folders.Checked;
    public bool IncludeShortcuts => _shortcuts.Checked;

    private OrganizeOptions Options() => new()
    {
        TargetRoot = _targetRoot,
        IncludeFolders = _folders.Checked,
        IncludeShortcuts = _shortcuts.Checked,
    };

    private void Replan()
    {
        List<PlannedMove> plan;
        try { plan = _planner(Options()); }
        catch (Exception ex)
        {
            Log.Error("規劃整理失敗", ex);
            plan = new List<PlannedMove>();
            _empty.Text = $"讀取{_scope}失敗：" + ex.Message;
        }

        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Groups.Clear();
        var groups = new Dictionary<string, ListViewGroup>();
        foreach (var m in plan)
        {
            if (!groups.TryGetValue(m.Category, out var g))
            {
                g = new ListViewGroup(m.Category, m.Category);
                groups[m.Category] = g;
                _list.Groups.Add(g);
            }
            var item = new ListViewItem(m.Name, _icons.IndexOf(m.Source, m.IsDirectory), g) { Tag = m, Checked = true, ToolTipText = m.Source };
            item.SubItems.Add(Path.GetFileName(_targetRoot) + "\\" + m.Category);
            _list.Items.Add(item);
        }
        foreach (var g in groups.Values) g.Header = $"{g.Name}（{g.Items.Count}）";
        _list.EndUpdate();
        _filling = false;

        bool any = plan.Count > 0;
        _list.Visible = any;
        _empty.Visible = !any;
        UpdateSummary();
    }

    private void SetAll(bool on)
    {
        _filling = true;
        _list.BeginUpdate();
        foreach (ListViewItem i in _list.Items) i.Checked = on;
        _list.EndUpdate();
        _filling = false;
        UpdateSummary();
    }

    private List<PlannedMove> CheckedMoves()
        => _list.CheckedItems.Cast<ListViewItem>().Select(i => (PlannedMove)i.Tag!).ToList();

    private void UpdateSummary()
    {
        int total = _list.Items.Count, chosen = _list.CheckedItems.Count;
        int cats = CheckedMoves().Select(m => m.Category).Distinct().Count();
        _summary.Text = total == 0 ? "" : $"共 {total} 個項目，要移動 {chosen} 個（{cats} 個分類）";
        _start.Enabled = chosen > 0;
    }

    private void Start()
    {
        var moves = CheckedMoves();
        if (moves.Count == 0) return;
        Confirmed?.Invoke(moves, Options());
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _icons.Dispose();
        base.Dispose(disposing);
    }
}

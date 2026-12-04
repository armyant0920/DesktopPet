using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.Core.Features;

namespace DesktopPet.App.UI;

/// <summary>
/// 寵物旁邊跳出來的搜尋框：打字即時找檔名。
/// Enter 開啟、Ctrl+Enter 開啟所在資料夾、Esc 關閉；點到別的地方會自動關閉。
/// </summary>
internal sealed class SearchWindow : Form
{
    private readonly FileIndex _index;
    private readonly string? _scopeRoot;
    private readonly TextBox _box;
    private readonly ListView _list;
    private readonly Label _status;
    private readonly ShellIcons _icons;
    private readonly System.Windows.Forms.Timer _debounce;
    private readonly ContextMenuStrip _itemMenu;
    private int _searchVersion;
    private bool _menuOpen;
    private Rectangle? _anchor;
    private readonly System.Diagnostics.Stopwatch _sinceShown = new();

    /// <summary>使用者開啟了某個結果。</summary>
    public event Action<FileHit>? Opened;

    /// <param name="title">視窗標題（預設「搜尋檔案」）。</param>
    /// <param name="scopeRoot">只在某個資料夾裡找時傳入：位置欄顯示相對於這個資料夾的路徑。</param>
    public SearchWindow(FileIndex index, string? title = null, string? scopeRoot = null)
    {
        _index = index;
        _scopeRoot = scopeRoot?.TrimEnd('\\', '/');
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title ?? "搜尋檔案";
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        ClientSize = new Size(600, 380);
        MinimumSize = new Size(360, 220);
        Padding = new Padding(8);

        _box = new TextBox { Dock = DockStyle.Top, PlaceholderText = "輸入檔名（多個關鍵字用空白分開；.pdf 只找 PDF）", Margin = new Padding(0, 0, 0, 6) };
        _icons = new ShellIcons(LogicalToDeviceUnits(16));
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            SmallImageList = _icons.List,
        };
        _list.Columns.Add("名稱", 230);
        _list.Columns.Add("位置", 230);
        _list.Columns.Add("修改日期", 110);
        _status = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 22, TextAlign = ContentAlignment.MiddleLeft, ForeColor = SystemColors.GrayText };
        var spacer = new Panel { Dock = DockStyle.Top, Height = 6 };

        Controls.Add(_list);
        Controls.Add(spacer);
        Controls.Add(_box);
        Controls.Add(_status);
        ResumeLayout(false);
        PerformLayout();

        _itemMenu = new ContextMenuStrip();
        _itemMenu.Items.Add("開啟", null, (_, _) => OpenSelected(folder: false));
        _itemMenu.Items.Add("開啟所在資料夾", null, (_, _) => OpenSelected(folder: true));
        _itemMenu.Items.Add("複製路徑", null, (_, _) => { if (Selected is { } h) Clipboard.SetText(h.Path); });
        _itemMenu.Opened += (_, _) => _menuOpen = true;
        _itemMenu.Closed += (_, _) => _menuOpen = false;
        _list.ContextMenuStrip = _itemMenu;

        _debounce = new System.Windows.Forms.Timer { Interval = 120 };
        _debounce.Tick += (_, _) => { _debounce.Stop(); RunSearch(); };
        _box.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _box.KeyDown += OnBoxKeyDown;
        _list.DoubleClick += (_, _) => OpenSelected(folder: false);
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { OpenSelected(e.Control); e.Handled = true; } };
        UpdateStatus(null);
    }

    /// <summary>放在某個螢幕位置附近（例如寵物頭上），不超出工作區。</summary>
    public void PlaceNear(Rectangle anchor)
    {
        _anchor = anchor;
        if (IsHandleCreated) Place(anchor);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // 這時 DPI 縮放已經套用，視窗大小才是最後的大小
        if (_anchor is { } a) Place(a);
        else CenterToScreen();
    }

    private void Place(Rectangle anchor)
    {
        var area = Screen.FromRectangle(anchor).WorkingArea;
        int x = anchor.Left + anchor.Width / 2 - Width / 2;
        int y = anchor.Top - Height - 8;
        if (y < area.Top) y = anchor.Bottom + 8;
        Location = new Point(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _sinceShown.Restart();
        Activate();
        _box.Focus();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // 剛出現時可能因為選單關閉而短暫失去焦點，不要馬上關掉
        if (_sinceShown.ElapsedMilliseconds < 500) return;
        if (!_menuOpen) BeginInvoke(() => { if (!_menuOpen && !IsDisposed && !ContainsFocus) Close(); });
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Down or Keys.Up && _list.Items.Count > 0)
        {
            int i = _list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] : -1;
            i = Math.Clamp(i + (e.KeyCode == Keys.Down ? 1 : -1), 0, _list.Items.Count - 1);
            _list.Items[i].Selected = true;
            _list.EnsureVisible(i);
            e.Handled = e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            _debounce.Stop();
            if (_list.Items.Count == 0) RunSearch();
            OpenSelected(e.Control);
            e.Handled = e.SuppressKeyPress = true;
        }
    }

    /// <summary>索引更新完成時呼叫：重新搜尋一次。</summary>
    public void IndexUpdated()
    {
        if (IsDisposed) return;
        if (_box.Text.Trim().Length > 0) RunSearch();
        else UpdateStatus(null);
    }

    private void RunSearch()
    {
        string q = _box.Text.Trim();
        int version = ++_searchVersion;
        if (q.Length == 0)
        {
            _list.Items.Clear();
            UpdateStatus(null);
            return;
        }
        Task.Run(() => _index.Search(q, 100)).ContinueWith(t =>
        {
            if (IsDisposed || version != _searchVersion || t.IsFaulted) return;
            try { BeginInvoke(() => ShowResults(t.Result)); }
            catch (InvalidOperationException) { } // 視窗剛好關掉
        });
    }

    private void ShowResults(List<FileHit> hits)
    {
        if (IsDisposed || hits.Count > 0 && _box.Text.Trim().Length == 0) return;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var h in hits)
        {
            var item = new ListViewItem(h.Name, _icons.IndexOf(h.Path, h.IsDirectory)) { Tag = h, ToolTipText = h.Path };
            item.SubItems.Add(ShortDir(h.Path));
            item.SubItems.Add(h.Modified.ToString("yyyy/MM/dd HH:mm"));
            _list.Items.Add(item);
        }
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        _list.EndUpdate();
        UpdateStatus(hits.Count);
    }

    private string ShortDir(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        if (_scopeRoot != null && dir.StartsWith(_scopeRoot, StringComparison.OrdinalIgnoreCase))
        {
            var rest = dir[_scopeRoot.Length..].TrimStart('\\', '/');
            return rest.Length == 0 ? "（這裡）" : "." + Path.DirectorySeparatorChar + rest;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return dir.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + dir[home.Length..] : dir;
    }

    private void UpdateStatus(int? count)
    {
        string idx = _index.IsBuilding ? $"索引更新中…（目前 {_index.Count:N0} 個項目）" : $"已索引 {_index.Count:N0} 個項目";
        _status.Text = count switch
        {
            null => idx + "　Enter 開啟・Ctrl+Enter 開啟資料夾・Esc 關閉",
            0 => "找不到符合的檔案。　" + idx,
            >= 100 => "顯示前 100 筆，請再多打幾個字。　" + idx,
            _ => $"找到 {count} 筆。　" + idx,
        };
    }

    private FileHit? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as FileHit : null;

    private void OpenSelected(bool folder)
    {
        if (Selected is not { } hit) return;
        try
        {
            if (folder) Process.Start("explorer.exe", $"/select,\"{hit.Path}\"");
            else Process.Start(new ProcessStartInfo(hit.Path) { UseShellExecute = true });
            Opened?.Invoke(hit);
            Close();
        }
        catch (Exception ex)
        {
            Log.Warn($"開啟失敗 {hit.Path}：{ex.Message}");
            _status.Text = "無法開啟：" + ex.Message;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _debounce.Dispose();
            _icons.Dispose();
            _itemMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}

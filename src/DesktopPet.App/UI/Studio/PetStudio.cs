using DesktopPet.Core.Definitions;
using DesktopPet.Core.Editing;
using DesktopPet.Core.Graphics;

namespace DesktopPet.App.UI.Studio;

/// <summary>工作室需要程式本體提供的東西。</summary>
internal sealed record StudioServices(
    Func<PetLibrary> GetLibrary,
    Action ReloadLibrary,
    Func<string, bool> IsBuiltIn,
    string UserPetsFolder,
    Action<string> AddToDesktop,
    Action<string> PetDeleted);

/// <summary>
/// 寵物工作室：挑一隻寵物 → 調顏色、形狀、動作 → 即時預覽 → 存檔（桌面上的寵物馬上更新）。
/// 內建寵物不能直接改，要先「做一隻新的」（繼承它，只存改過的地方）。
/// 「裝飾」分頁可以混搭其他品種的花紋、配件、特效，換眼睛和嘴巴，
/// 也可以用像素編輯器（<see cref="PixelEditorDialog"/>）自己畫眼睛、嘴巴、花紋、配件、特效。
/// 更進階的東西（動畫、特效的細節）在「JSON」分頁直接改，格式見 docs/PET_FORMAT.md。
/// </summary>
internal sealed class PetStudio : Form
{
    private readonly StudioServices _svc;
    private readonly ListView _list;
    private readonly ImageList _thumbs;
    private readonly Button _new, _delete, _folder;
    private readonly PreviewBox _preview;
    private readonly ComboBox _clips, _backdrop;
    private readonly CheckBox _faceLeft;
    private readonly ListBox _problems;
    private readonly TabControl _tabs;
    private readonly FieldPanel _fields;
    private readonly Panel _fieldScroll;
    private readonly Label _banner;
    private readonly DecorationPanel _decos;
    private readonly Panel _decoScroll;
    private readonly TabPage _pageDecos, _pageJson;
    private readonly TextBox _json;
    private readonly Label _jsonHint;
    private readonly Button _save, _toDesktop, _check;
    private readonly Label _status;
    private readonly System.Windows.Forms.Timer _jsonDebounce = new() { Interval = 700 };
    private readonly System.Windows.Forms.Timer _uiDebounce = new() { Interval = 60 };

    private PetLibrary _lib;
    private PetDraft? _draft;
    private bool _readOnly;
    private bool _selecting;
    private bool _jsonEditing;
    private string? _jsonError;
    private PetDefinition? _shownDef;

    public string? CurrentId => _draft?.Id;

    public PetStudio(StudioServices svc, string? selectId)
    {
        _svc = svc;
        _lib = svc.GetLibrary();
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "寵物工作室";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1040, 680);
        MinimumSize = new Size(860, 560);
        KeyPreview = true;

        // ── 左：寵物清單 ──
        _thumbs = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(LogicalToDeviceUnits(32), LogicalToDeviceUnits(32)) };
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            HeaderStyle = ColumnHeaderStyle.None,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            SmallImageList = _thumbs,
            ShowGroups = true,
        };
        _list.Columns.Add("寵物", LogicalToDeviceUnits(180));
        _new = new Button { Text = "以這隻為基礎做新寵物", Dock = DockStyle.Top, Height = 30 };
        _delete = new Button { Text = "刪除這隻", Dock = DockStyle.Top, Height = 28 };
        _folder = new Button { Text = "開啟我的寵物資料夾", Dock = DockStyle.Top, Height = 28 };
        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 8, 4, 8) };
        var leftButtons = new Panel { Dock = DockStyle.Bottom, Height = 100, Padding = new Padding(0, 6, 0, 0) };
        leftButtons.Controls.Add(_folder);
        leftButtons.Controls.Add(_delete);
        leftButtons.Controls.Add(_new);
        left.Controls.Add(_list);
        left.Controls.Add(leftButtons);

        // ── 中：預覽 ──
        _preview = new PreviewBox { Dock = DockStyle.Fill, Font = Font };
        _clips = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        _faceLeft = new CheckBox { Text = "面向左", AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
        _backdrop = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        _backdrop.Items.AddRange(new object[] { "淺色背景", "深色背景", "棋盤格", "桌面藍" });
        _backdrop.SelectedIndex = 0;
        var previewBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 4) };
        previewBar.Controls.Add(new Label { Text = "動作", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        previewBar.Controls.Add(_clips);
        previewBar.Controls.Add(_faceLeft);
        previewBar.Controls.Add(_backdrop);
        _problems = new ListBox { Dock = DockStyle.Bottom, Height = 96, IntegralHeight = false, HorizontalScrollbar = true };
        _check = new Button { Text = "模擬測試", AutoSize = true, Margin = new Padding(8, 2, 0, 0) };
        previewBar.Controls.Add(_check);
        var problemsTitle = new Label { Text = "檢查結果", Dock = DockStyle.Bottom, AutoSize = false, Height = 22, TextAlign = ContentAlignment.BottomLeft };
        var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 8, 4, 8) };
        middle.Controls.Add(_preview);
        middle.Controls.Add(previewBar);
        middle.Controls.Add(problemsTitle);
        middle.Controls.Add(_problems);

        // ── 右：欄位 / JSON ──
        _banner = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 52,
            Padding = new Padding(8, 4, 8, 4),
            BackColor = Color.FromArgb(0xFF, 0xF4, 0xCE),
            ForeColor = Color.FromArgb(0x5A, 0x45, 0x00),
            Text = "這是內建寵物，不能直接修改。\n按左下的「以這隻為基礎做新寵物」做一隻自己的版本。",
            Visible = false,
        };
        _fields = new FieldPanel();
        _fieldScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        _fieldScroll.Controls.Add(_fields);
        var pageFields = new TabPage("外觀與個性") { Padding = new Padding(0), UseVisualStyleBackColor = true };
        pageFields.Controls.Add(_fieldScroll);
        pageFields.Controls.Add(_banner);

        _decos = new DecorationPanel();
        _decos.SetCatalog(Decorations.Catalog(_lib));
        _decoScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        _decoScroll.Controls.Add(_decos);
        _pageDecos = new TabPage("裝飾") { Padding = new Padding(0), UseVisualStyleBackColor = true };
        _pageDecos.Controls.Add(_decoScroll);
        _pageDecos.Controls.Add(ReadOnlyBanner());

        _json = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            AcceptsTab = true,
            Font = new Font("Consolas", 10f),
            MaxLength = 0,
        };
        _jsonHint = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 44,
            Padding = new Padding(6, 4, 6, 4),
            ForeColor = SystemColors.GrayText,
            Text = "這隻寵物自己的 pet.json（只有和父寵物不同的地方）。可以直接改，停止打字後自動套用。\n欄位說明：docs/PET_FORMAT.md。存檔時會移除 // 註解。",
        };
        _pageJson = new TabPage("JSON（進階）") { UseVisualStyleBackColor = true };
        _pageJson.Controls.Add(_json);
        _pageJson.Controls.Add(_jsonHint);
        _tabs = new TabControl { Dock = DockStyle.Fill };
        _tabs.TabPages.Add(pageFields);
        _tabs.TabPages.Add(_pageDecos);
        _tabs.TabPages.Add(_pageJson);
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 8, 8, 8) };
        right.Controls.Add(_tabs);

        // ── 下：狀態列與按鈕 ──
        _status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        _save = new Button { Text = "儲存", AutoSize = true, MinimumSize = new Size(90, 30), Dock = DockStyle.Right };
        _toDesktop = new Button { Text = "放到桌面", AutoSize = true, MinimumSize = new Size(90, 30), Dock = DockStyle.Right };
        var close = new Button { Text = "關閉", AutoSize = true, MinimumSize = new Size(80, 30), Dock = DockStyle.Right };
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 8, 8, 8) };
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_toDesktop);
        bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        bottom.Controls.Add(_save);
        bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        bottom.Controls.Add(close);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(left, 0, 0);
        grid.Controls.Add(middle, 1, 0);
        grid.Controls.Add(right, 2, 0);
        Controls.Add(grid);
        Controls.Add(bottom);
        ResumeLayout(false);
        PerformLayout();

        // ── 事件 ──
        _list.SelectedIndexChanged += (_, _) => OnListSelection();
        _list.Resize += (_, _) => { if (_list.Columns.Count > 0) _list.Columns[0].Width = Math.Max(60, _list.ClientSize.Width - 4); };
        _new.Click += (_, _) => CreateFromSelected();
        _delete.Click += (_, _) => DeleteSelected();
        _folder.Click += (_, _) => OpenUserFolder();
        _clips.SelectedIndexChanged += (_, _) => { if (_clips.SelectedItem is ClipItem c) _preview.Play(c.Name); };
        _faceLeft.CheckedChanged += (_, _) => _preview.FaceLeft = _faceLeft.Checked;
        _backdrop.SelectedIndexChanged += (_, _) =>
        {
            _preview.Backdrop = _backdrop.SelectedIndex switch
            {
                1 => Color.FromArgb(0x20, 0x22, 0x28),
                2 => Color.Transparent,
                3 => Color.FromArgb(0x1E, 0x5A, 0x9C),
                _ => Color.FromArgb(0xE8, 0xEC, 0xF2),
            };
            _preview.Invalidate();
        };
        _fields.ActionRequested += OnFieldAction;
        _decos.Failed += msg => MessageBox.Show(this, "沒辦法加上這個裝飾：" + msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        _decos.DrawRequested += OpenPixelEditor;
        _check.Click += (_, _) => RunCheck();
        _save.Click += (_, _) => Save();
        _toDesktop.Click += (_, _) => PutOnDesktop();
        close.Click += (_, _) => Close();
        _json.TextChanged += (_, _) =>
        {
            if (!_jsonEditing || _readOnly) return;
            _jsonDebounce.Stop();
            _jsonDebounce.Start();
        };
        _json.Enter += (_, _) => _jsonEditing = true;
        _json.Leave += (_, _) => { _jsonEditing = false; if (_jsonDebounce.Enabled) { _jsonDebounce.Stop(); ApplyJson(); } };
        _jsonDebounce.Tick += (_, _) => { _jsonDebounce.Stop(); ApplyJson(); };
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_tabs.SelectedTab == _pageJson) ShowJson();
            else if (_tabs.SelectedTab == _pageDecos) _decos.RefreshValues();
        };
        _uiDebounce.Tick += (_, _) => { _uiDebounce.Stop(); RefreshFromDraft(); };

        // 視窗還沒建立前，清單的選取事件不一定會觸發：直接打開
        if (FillList(selectId) is { } first) Open(first);
        UpdateButtons();
    }

    // ───────── 清單 ─────────

    /// <summary>重新列出所有寵物並選取一隻，回傳被選取的 id。</summary>
    private string? FillList(string? selectId)
    {
        _selecting = true;
        try
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Groups.Clear();
            _thumbs.Images.Clear();
            var mine = new ListViewGroup("mine", "我的寵物");
            var builtIn = new ListViewGroup("builtin", "內建寵物");
            _list.Groups.Add(mine);
            _list.Groups.Add(builtIn);
            int size = _thumbs.ImageSize.Width;
            foreach (var def in _lib.Playable)
            {
                int img = -1;
                try
                {
                    _thumbs.Images.Add(IconFactory.Render(def, size));
                    img = _thumbs.Images.Count - 1;
                }
                catch (Exception ex) { Log.Warn($"縮圖失敗 {def.Id}：{ex.Message}"); }
                bool isBuiltIn = _svc.IsBuiltIn(def.Directory);
                var item = new ListViewItem($"{def.Name}（{def.Id}）", img, isBuiltIn ? builtIn : mine) { Tag = def.Id, ToolTipText = def.Description };
                _list.Items.Add(item);
            }
            if (mine.Items.Count == 0)
                _list.Items.Add(new ListViewItem("（還沒有，先選一隻內建寵物再按下面的按鈕）", -1, mine) { ForeColor = SystemColors.GrayText });
            _list.EndUpdate();
        }
        finally { _selecting = false; }

        var target = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => (string?)i.Tag == (selectId ?? _draft?.Id))
            ?? _list.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag != null);
        if (target != null)
        {
            target.Selected = true;
            target.EnsureVisible();
        }
        return target?.Tag as string;
    }

    private Label ReadOnlyBanner() => new()
    {
        Dock = DockStyle.Top,
        AutoSize = false,
        Height = 52,
        Padding = new Padding(8, 4, 8, 4),
        BackColor = _banner.BackColor,
        ForeColor = _banner.ForeColor,
        Text = _banner.Text,
        Visible = false,
    };

    private string? SelectedId => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as string : null;

    private void OnListSelection()
    {
        if (_selecting) return;
        var id = SelectedId;
        if (id == null || id == _draft?.Id) return;
        if (!ConfirmDiscard())
        {
            // 取消：選回原本那隻
            _selecting = true;
            foreach (ListViewItem i in _list.Items) i.Selected = (string?)i.Tag == _draft?.Id;
            _selecting = false;
            return;
        }
        Open(id);
    }

    private void Open(string id)
    {
        if (_draft != null) _draft.Changed -= OnDraftChanged;
        try
        {
            _draft = PetDraft.Open(_lib, id);
        }
        catch (Exception ex)
        {
            Log.Error("打開寵物失敗 " + id, ex);
            _draft = null;
            _status.Text = "打不開：" + ex.Message;
        }
        _readOnly = _draft == null || _svc.IsBuiltIn(_draft.Directory);
        _jsonError = null;
        if (_draft != null) _draft.Changed += OnDraftChanged;
        _banner.Visible = _readOnly && _draft != null;
        foreach (var b in _pageDecos.Controls.OfType<Label>()) b.Visible = _banner.Visible;
        _fields.Bind(_draft, _readOnly);
        _decos.Bind(_draft, _readOnly);
        _json.ReadOnly = _readOnly;
        FillClips();
        _shownDef = null;
        RefreshFromDraft();
        if (_tabs.SelectedTab == _pageJson) ShowJson();
        _fieldScroll.AutoScrollPosition = Point.Empty;
        _decoScroll.AutoScrollPosition = Point.Empty;
    }

    private void FillClips()
    {
        var keep = (_clips.SelectedItem as ClipItem)?.Name ?? PreviewBox.ShowreelName;
        _clips.BeginUpdate();
        _clips.Items.Clear();
        _clips.Items.Add(new ClipItem(PreviewBox.ShowreelName, "輪播常用動作"));
        if (_draft?.Definition is { } def)
            foreach (var name in def.Animations.Keys.OrderBy(ClipNames.Order).ThenBy(n => n, StringComparer.Ordinal))
                _clips.Items.Add(new ClipItem(name, ClipNames.Label(name)));
        _clips.EndUpdate();
        _clips.SelectedItem = _clips.Items.Cast<ClipItem>().FirstOrDefault(c => c.Name == keep) ?? _clips.Items[0];
    }

    // ───────── 草稿改變 → 更新畫面 ─────────

    private void OnDraftChanged()
    {
        // 拖滑桿時一秒會改很多次：合併起來更新
        if (!_uiDebounce.Enabled) _uiDebounce.Start();
    }

    private void RefreshFromDraft()
    {
        if (IsDisposed) return;
        var d = _draft;
        if (d?.Definition != _shownDef)
        {
            _shownDef = d?.Definition;
            _preview.SetDefinition(_shownDef);
        }
        _fields.RefreshValues();
        if (_tabs.SelectedTab == _pageDecos) _decos.RefreshValues();
        if (_tabs.SelectedTab == _pageJson && !_jsonEditing) ShowJson();
        ShowProblems(d?.Diagnostics);
        UpdateButtons();
    }

    private void ShowProblems(IEnumerable<Diagnostic>? diags, string? extra = null)
    {
        _problems.BeginUpdate();
        _problems.Items.Clear();
        if (_jsonError != null) _problems.Items.Add("✘ JSON 格式錯誤：" + _jsonError);
        var list = diags?.ToList() ?? new List<Diagnostic>();
        foreach (var x in list.OrderBy(x => x.Severity == Severity.Error ? 0 : 1))
            _problems.Items.Add((x.Severity == Severity.Error ? "✘ " : "⚠ ") + (x.Path.Length > 0 ? x.Path + "：" : "") + x.Message);
        if (_draft != null && list.Count == 0 && _jsonError == null)
            _problems.Items.Add(extra ?? "✔ 沒有發現問題");
        else if (extra != null) _problems.Items.Add(extra);
        _problems.EndUpdate();
    }

    private void UpdateButtons()
    {
        var d = _draft;
        _new.Enabled = d != null;
        _delete.Enabled = d != null && !_readOnly;
        _save.Enabled = d != null && !_readOnly && d.Dirty;
        _toDesktop.Enabled = d?.Definition != null && !d.HasErrors;
        _check.Enabled = d?.Definition != null;
        string state = d == null ? "" : _readOnly ? "內建寵物（唯讀）" : d.Dirty ? "● 有還沒存檔的修改" : "已儲存";
        _status.Text = d == null ? "選一隻寵物開始。" : $"{d.Id}　{state}　{(d.HasErrors ? "（有錯誤，預覽顯示的是上一個正確的版本）" : "")}";
        Text = d == null ? "寵物工作室" : $"寵物工作室 - {d.GetString("name") ?? d.Id}{(d.Dirty ? " *" : "")}";
    }

    // ───────── JSON 分頁 ─────────

    private void ShowJson()
    {
        if (_draft == null) { _json.Text = ""; return; }
        var text = _draft.ToJson().Replace("\n", "\r\n");
        if (_json.Text != text)
        {
            bool was = _jsonEditing;
            _jsonEditing = false;
            _json.Text = text;
            _jsonEditing = was;
        }
    }

    private void ApplyJson()
    {
        if (_draft == null || _readOnly) return;
        try
        {
            _draft.ReplaceOwn(_json.Text);
            _jsonError = null;
        }
        catch (Exception ex)
        {
            _jsonError = ex.Message;
        }
        RefreshFromDraft();
        FillClips();
    }

    // ───────── 像素編輯器 ─────────

    private void OpenPixelEditor(Func<PetDraft, Drawing> start)
    {
        if (_draft == null || _readOnly) return;
        Drawing drawing;
        try { drawing = start(_draft); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, "沒辦法打開像素編輯器：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using (var dlg = new PixelEditorDialog(_draft, drawing)) dlg.ShowDialog(this);
        _decos.Bind(_draft, _readOnly);
        RefreshFromDraft();
    }

    // ───────── 動作 ─────────

    private void OnFieldAction(string id)
    {
        if (_draft == null || _readOnly) return;
        switch (id)
        {
            case EditorFields.ActionAutoPalette:
            {
                uint cur = _draft.GetColor('3') ?? 0xFF50A4F0;
                using var dlg = new ColorDialog { FullOpen = true, AnyColor = true, Color = Color.FromArgb(255, Argb.R(cur), Argb.G(cur), Argb.B(cur)) };
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _draft.SetColors(PaletteGenerator.FromBase(0xFF000000u | ((uint)dlg.Color.ToArgb() & 0xFFFFFFu)));
                break;
            }
            case EditorFields.ActionRandomPalette:
                _draft.SetColors(PaletteGenerator.FromBase(PaletteGenerator.RandomBase(new Core.Rng(Environment.TickCount))));
                break;
        }
    }

    private void CreateFromSelected()
    {
        var baseId = _draft?.Id;
        if (baseId == null || !ConfirmDiscard()) return;
        var baseDef = _lib.All[baseId];
        bool Taken(string id) => _lib.All.ContainsKey(id) || Directory.Exists(Path.Combine(_svc.UserPetsFolder, id));
        var newId = PetIds.Unique(baseId, Taken);
        try
        {
            var name = baseDef.Name.StartsWith("我的", StringComparison.Ordinal) ? baseDef.Name + " 2" : "我的" + baseDef.Name;
            var d = PetDraft.CreateFrom(_lib, baseId, newId, _svc.UserPetsFolder, name);
            d.Save();
            Log.Info($"工作室：新寵物 {newId}（以 {baseId} 為基礎）");
            ReloadAndSelect(newId);
            _status.Text = $"已建立「{newId}」，可以開始修改了。改完記得按「儲存」。";
        }
        catch (Exception ex)
        {
            Log.Error("建立寵物失敗", ex);
            MessageBox.Show(this, "建立失敗：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void DeleteSelected()
    {
        if (_draft == null || _readOnly) return;
        var d = _draft;
        var answer = MessageBox.Show(this,
            $"要刪除「{d.GetString("name")}」（{d.Id}）嗎？\n\n檔案會移到「{TrashFolder}」，需要時可以搬回來。\n桌面上的這隻寵物也會被移除。",
            "刪除寵物", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        try
        {
            Directory.CreateDirectory(TrashFolder);
            var dest = Path.Combine(TrashFolder, $"{d.Id}-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.Move(d.Directory, dest);
            Log.Info($"工作室：{d.Id} 移到 {dest}");
            d.Changed -= OnDraftChanged;
            _draft = null;
            _svc.PetDeleted(d.Id);
            ReloadAndSelect(null);
        }
        catch (Exception ex)
        {
            Log.Error("刪除寵物失敗", ex);
            MessageBox.Show(this, "刪除失敗：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private string TrashFolder => Path.Combine(Path.GetDirectoryName(_svc.UserPetsFolder.TrimEnd('\\', '/'))!, "pets-trash");

    private void OpenUserFolder()
    {
        Directory.CreateDirectory(_svc.UserPetsFolder);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_svc.UserPetsFolder) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("開啟資料夾失敗：" + ex.Message); }
    }

    private void RunCheck()
    {
        if (_draft == null) return;
        UseWaitCursor = true;
        try
        {
            var result = _draft.SmokeTest(60);
            ShowProblems(result, "✔ 模擬 60 秒（點擊、拖曳、丟出去、睡覺）沒有問題");
        }
        finally { UseWaitCursor = false; }
    }

    private bool Save()
    {
        var d = _draft;
        if (d == null || _readOnly) return false;
        if (_jsonDebounce.Enabled) { _jsonDebounce.Stop(); ApplyJson(); }
        if (_jsonError != null)
        {
            MessageBox.Show(this, "JSON 分頁有格式錯誤，請先修正：\n" + _jsonError, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        var problems = d.SmokeTest(30).Where(x => x.Severity == Severity.Error).ToList();
        if (problems.Count > 0)
        {
            var answer = MessageBox.Show(this,
                "這個版本有錯誤，存檔後桌面上的這隻寵物會維持舊版本：\n\n" + string.Join("\n", problems.Take(5).Select(p => p.Message)) + "\n\n還是要存嗎？",
                "儲存", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return false;
        }
        try
        {
            d.Save();
            Log.Info($"工作室：儲存 {d.FilePath}");
            ReloadAndSelect(d.Id);
            _status.Text = $"已儲存到 {d.FilePath}（桌面上的寵物已更新）";
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("儲存寵物失敗", ex);
            MessageBox.Show(this, "儲存失敗：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private void PutOnDesktop()
    {
        if (_draft == null) return;
        if (_draft.Dirty && !_readOnly && !Save()) return;
        _svc.AddToDesktop(_draft.Id);
    }

    /// <summary>重新載入程式庫（桌面上的寵物也會更新），再選回某隻。</summary>
    private void ReloadAndSelect(string? id)
    {
        _svc.ReloadLibrary();
        _lib = _svc.GetLibrary();
        _decos.SetCatalog(Decorations.Catalog(_lib));
        var keepDraft = _draft;
        if (id != null && keepDraft?.Id == id && !keepDraft.Dirty)
        {
            // 同一隻剛存檔：重新從磁碟打開，確保看到的就是存下來的內容
            keepDraft.Changed -= OnDraftChanged;
            _draft = null;
        }
        FillList(id);
        if (id != null && _draft?.Id != id) Open(id);
        else if (id == null && _draft == null && SelectedId is { } first) Open(first);
        UpdateButtons();
    }

    /// <summary>有未存檔的修改時詢問。回傳 false = 使用者取消。</summary>
    private bool ConfirmDiscard()
    {
        if (_draft is not { Dirty: true } d || _readOnly) return true;
        var answer = MessageBox.Show(this, $"「{d.GetString("name") ?? d.Id}」有還沒存檔的修改，要先儲存嗎？", "寵物工作室",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return answer switch
        {
            DialogResult.Yes => Save(),
            DialogResult.No => true,
            _ => false,
        };
    }

    /// <summary>從外面要求切換到某隻寵物（例如從寵物的右鍵選單打開）。</summary>
    public void SelectPet(string id)
    {
        if (id == _draft?.Id || !ConfirmDiscard()) return;
        FillList(id);
        if (_draft?.Id != id) Open(id);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !ConfirmDiscard()) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S)) { Save(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_draft != null) _draft.Changed -= OnDraftChanged;
            _jsonDebounce.Dispose();
            _uiDebounce.Dispose();
            _thumbs.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record ClipItem(string Name, string Label)
    {
        public override string ToString() => Label;
    }
}

/// <summary>動畫的中文名稱與在選單裡的順序。</summary>
internal static class ClipNames
{
    private static readonly (string Name, string Label)[] Known =
    {
        ("idle", "待機"), ("idle_look", "東張西望"), ("idle_bounce", "原地彈跳"), ("shake", "甩一甩"),
        ("walk", "走路"), ("turn", "轉身"),
        ("jump_prep", "起跳準備"), ("jump_charge", "蓄力"), ("jump_up", "往上跳"), ("jump_fall", "往下掉"), ("land", "落地"),
        ("fall", "被丟出去"), ("drag", "被抓著"),
        ("sleep_start", "準備睡覺"), ("sleep", "睡覺"), ("wake", "醒來"),
        ("happy", "開心"), ("surprised", "嚇一跳"), ("dizzy", "頭暈"), ("petted", "被摸摸"),
        ("teleport_out", "瞬間移動（消失）"), ("teleport_in", "瞬間移動（出現）"),
        ("dash_prep", "衝刺準備"), ("dash", "衝刺"), ("dash_stop", "衝刺煞車"),
    };

    public static int Order(string name)
    {
        int i = Array.FindIndex(Known, k => k.Name == name);
        return i < 0 ? Known.Length : i;
    }

    public static string Label(string name)
    {
        int i = Array.FindIndex(Known, k => k.Name == name);
        return i < 0 ? name : $"{Known[i].Label}（{name}）";
    }
}

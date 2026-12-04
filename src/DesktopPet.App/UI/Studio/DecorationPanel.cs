using DesktopPet.Core.Editing;

namespace DesktopPet.App.UI.Studio;

/// <summary>
/// 工作室的「裝飾」分頁：換眼睛、嘴巴，混搭其他品種的花紋、身體裡的東西、配件、特效。
/// 勾選 = 加上去（需要的像素圖、顏色自動複製），取消 = 拿掉；勾著的裝飾下面有滑桿可以調。
/// 邏輯都在 Core（<see cref="Decorations"/>、<see cref="FaceStyles"/>），這裡只負責顯示。
/// </summary>
internal sealed class DecorationPanel : TableLayoutPanel
{
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 400 };
    private readonly List<Item> _items = new();
    private readonly List<ParamRow> _params = new();
    private readonly ComboBox _eyes = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _mouth = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly List<EyeStyle> _eyeChoices = new();
    private readonly List<MouthStyle> _mouthChoices = new();
    private RadioButton? _noInner;
    private IReadOnlyList<Decoration> _catalog = Array.Empty<Decoration>();
    private PetDraft? _draft;
    private bool _readOnly;
    private bool _loading;

    /// <summary>加裝飾失敗（例如調色盤的字元用完了）。</summary>
    public event Action<string>? Failed;

    public DecorationPanel()
    {
        ColumnCount = 2;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Padding = new Padding(4, 0, 4, 8);
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _eyes.Anchor = _mouth.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _eyes.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _eyes.SelectedIndex < 0 || _eyes.SelectedIndex >= _eyeChoices.Count) return;
            Edit(d => FaceStyles.SetEyes(d, _eyeChoices[_eyes.SelectedIndex].Id));
        };
        _mouth.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _mouth.SelectedIndex < 0 || _mouth.SelectedIndex >= _mouthChoices.Count) return;
            Edit(d => FaceStyles.SetMouth(d, _mouthChoices[_mouth.SelectedIndex].Id));
        };
        _tips.SetToolTip(_eyes, "只換平常的眼睛（眨眼也會跟著換）；開心、驚訝、睡覺時的表情不變。");
        _tips.SetToolTip(_mouth, "只換平常的嘴巴；張嘴、打哈欠等表情不變。");
        Build();
    }

    /// <summary>換一份裝飾目錄（程式庫重新載入之後）。</summary>
    public void SetCatalog(IReadOnlyList<Decoration> catalog)
    {
        if (catalog.Select(d => d.Id).SequenceEqual(_catalog.Select(d => d.Id))) _catalog = catalog;
        else
        {
            _catalog = catalog;
            Build();
        }
        RefreshValues();
    }

    /// <summary>換成另一隻寵物（null = 清空）。</summary>
    public void Bind(PetDraft? draft, bool readOnly)
    {
        _draft = draft;
        _readOnly = readOnly;
        _loading = true;
        try
        {
            _eyeChoices.Clear();
            _mouthChoices.Clear();
            if (draft != null)
            {
                _eyeChoices.AddRange(FaceStyles.AvailableEyes(draft));
                _mouthChoices.AddRange(FaceStyles.AvailableMouths(draft));
            }
            _eyes.Items.Clear();
            _eyes.Items.AddRange(_eyeChoices.Select(e => (object)e.Label).ToArray());
            _mouth.Items.Clear();
            _mouth.Items.AddRange(_mouthChoices.Select(m => (object)m.Label).ToArray());
        }
        finally { _loading = false; }
        RefreshValues();
    }

    // ───────── 建立畫面 ─────────

    private void Build()
    {
        SuspendLayout();
        var old = Controls.Cast<Control>().Where(c => c != _eyes && c != _mouth).ToList();
        Controls.Clear();
        foreach (var c in old) c.Dispose();
        RowStyles.Clear();
        RowCount = 0;
        _items.Clear();
        _params.Clear();
        _noInner = null;

        Title("表情");
        Note("只換平常的樣子：開心、驚訝、睡覺時的表情不變。");
        AddLabeled("眼睛", _eyes);
        AddLabeled("嘴巴", _mouth);

        Section(DecorationKind.Pattern, "花紋", "會跟著身體一起變形；換身體顏色後，用到外框和身體色階的部分會自動配合。");

        Title("身體裡的東西");
        Note("一隻寵物只能有一種。");
        _noInner = new RadioButton { Text = "沒有", AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        _noInner.CheckedChanged += (_, _) =>
        {
            if (!_loading && _noInner.Checked) Edit(d => Decorations.SetInner(d, null));
        };
        AddFull(_noInner);
        foreach (var deco in _catalog.Where(x => x.Kind == DecorationKind.Inner))
        {
            var radio = new RadioButton { Text = deco.Title, AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
            radio.CheckedChanged += (_, _) =>
            {
                if (!_loading && radio.Checked) Edit(d => Decorations.SetInner(d, deco));
            };
            AddItem(deco, radio);
        }

        Section(DecorationKind.Accessory, "配件", "頭上的嫩芽、冰晶、繞著轉的星星…。可以同時戴好幾個，用滑桿調位置。");
        Section(DecorationKind.Ambient, "特效", "平常會自己冒出來的東西。");

        AddFull(new Label
        {
            Text = "需要的像素圖和顏色會自動複製到這隻寵物裡；拿掉時，只有它用到的也會一起清掉。"
                   + "\n想自己畫新的裝飾：在「JSON（進階）」分頁編輯，格式見 docs/PET_FORMAT.md。",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            MaximumSize = new Size(LogicalToDeviceUnits(340), 0),
            Margin = new Padding(0, 16, 0, 4),
        });
        ResumeLayout(true);
    }

    private void Section(DecorationKind kind, string title, string note)
    {
        Title(title);
        Note(note);
        bool any = false;
        foreach (var deco in _catalog.Where(x => x.Kind == kind))
        {
            any = true;
            var box = new CheckBox { Text = deco.Title, AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
            box.CheckedChanged += (_, _) =>
            {
                if (!_loading) Edit(d => deco.SetOn(d, box.Checked));
            };
            AddItem(deco, box);
        }
        if (!any) Note("（目前沒有）");
    }

    private void AddItem(Decoration deco, ButtonBase box)
    {
        _tips.SetToolTip(box, $"來自「{deco.SourceName}」（{deco.Id}）");
        AddFull(box);
        _items.Add(new Item(deco, box));
        foreach (var p in deco.Params)
        {
            var label = new Label { Text = p.Label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(22, 4, 8, 4) };
            var editor = new NumberEditor(new Field(p.Label, "", p.Integer ? FieldKind.Integer : FieldKind.Number, p.Min, p.Max))
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
            };
            editor.ValueCommitted += v =>
            {
                if (!_loading) Edit(d => deco.Set(d, p.Id, v));
            };
            if (p.Help.Length > 0)
            {
                _tips.SetToolTip(label, p.Help);
                _tips.SetToolTip(editor, p.Help);
            }
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(label, 0, RowCount);
            Controls.Add(editor, 1, RowCount);
            RowCount++;
            _params.Add(new ParamRow(deco, p, label, editor));
        }
    }

    private void Title(string text) => AddFull(new Label
    {
        Text = text,
        AutoSize = true,
        Font = new Font(Font.FontFamily, Font.Size * 1.15f, FontStyle.Bold),
        Margin = new Padding(0, 14, 0, 2),
    });

    private void Note(string text) => AddFull(new Label
    {
        Text = text,
        AutoSize = true,
        ForeColor = SystemColors.GrayText,
        MaximumSize = new Size(LogicalToDeviceUnits(340), 0),
        Margin = new Padding(0, 0, 0, 4),
    });

    private void AddLabeled(string text, Control editor)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) }, 0, RowCount);
        Controls.Add(editor, 1, RowCount);
        RowCount++;
    }

    private void AddFull(Control c)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount++);
        SetColumnSpan(c, 2);
    }

    // ───────── 資料 ↔ 畫面 ─────────

    private void Edit(Action<PetDraft> change)
    {
        if (_draft == null || _readOnly) return;
        try { change(_draft); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log.Warn("裝飾：" + ex.Message);
            Failed?.Invoke(ex.Message);
            RefreshValues();
        }
    }

    /// <summary>從草稿重新讀取（草稿改變後呼叫）。</summary>
    public void RefreshValues()
    {
        var d = _draft;
        bool enabled = d != null && !_readOnly;
        _loading = true;
        SuspendLayout();
        try
        {
            _eyes.Enabled = _mouth.Enabled = enabled;
            _eyes.SelectedIndex = d != null && FaceStyles.CurrentEyes(d) is { } eye ? _eyeChoices.IndexOf(eye) : -1;
            _mouth.SelectedIndex = d != null && FaceStyles.CurrentMouth(d) is { } mouth ? _mouthChoices.IndexOf(mouth) : -1;

            var on = new HashSet<Decoration>();
            foreach (var item in _items)
            {
                bool isOn = d != null && item.Deco.IsOn(d);
                if (isOn) on.Add(item.Deco);
                switch (item.Box)
                {
                    case CheckBox c: c.Checked = isOn; break;
                    case RadioButton r: r.Checked = isOn; break;
                }
                item.Box.Enabled = enabled;
            }
            if (_noInner != null)
            {
                _noInner.Checked = d != null && d.Get("inner") == null;
                _noInner.Enabled = enabled;
            }
            foreach (var row in _params)
            {
                bool show = on.Contains(row.Deco);
                row.Label.Visible = row.Editor.Visible = show;
                row.Editor.Enabled = enabled;
                if (show && d != null && row.Deco.Get(d, row.Param.Id) is { } v) row.Editor.Value = v;
            }
        }
        finally
        {
            ResumeLayout(true);
            _loading = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    private sealed record Item(Decoration Deco, ButtonBase Box);
    private sealed record ParamRow(Decoration Deco, DecorationParam Param, Label Label, NumberEditor Editor);
}

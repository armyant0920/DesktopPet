using DesktopPet.Core.Editing;

namespace DesktopPet.App.UI.Studio;

/// <summary>
/// 工作室的「裝飾」分頁：換眼睛、嘴巴，混搭其他品種的花紋、身體裡的東西、配件、特效。
/// 勾選 = 加上去（需要的像素圖、顏色自動複製），取消 = 拿掉；勾著的裝飾下面有滑桿可以調。
/// 每一區都可以「自己畫…」（打開像素編輯器），最下面可以改畫或拿掉這隻寵物身上的東西。
/// 邏輯都在 Core（<see cref="Decorations"/>、<see cref="FaceStyles"/>、<see cref="Drawing"/>），這裡只負責顯示。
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
    private readonly List<Button> _drawButtons = new();
    private readonly List<DrawingTarget> _targetList = new();
    private ComboBox? _targets;
    private Button? _redraw, _remove;
    private IReadOnlyList<Decoration> _catalog = Array.Empty<Decoration>();
    private PetDraft? _draft;
    private bool _readOnly;
    private bool _loading;

    /// <summary>加裝飾失敗（例如調色盤的字元用完了）。</summary>
    public event Action<string>? Failed;

    /// <summary>要打開像素編輯器（參數：怎麼開始這次的「自己畫」）。</summary>
    public event Action<Func<PetDraft, Drawing>>? DrawRequested;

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
        _eyes.Parent?.Controls.Remove(_eyes);
        _mouth.Parent?.Controls.Remove(_mouth);
        var old = Controls.Cast<Control>().ToList();
        Controls.Clear();
        foreach (var c in old) c.Dispose();
        RowStyles.Clear();
        RowCount = 0;
        _items.Clear();
        _params.Clear();
        _drawButtons.Clear();
        _noInner = null;

        Title("表情");
        Note("只換平常的樣子：開心、驚訝、睡覺時的表情不變。");
        AddLabeled("眼睛", WithButton(_eyes, DrawButton("自己畫…", DrawKind.Eyes, "用像素編輯器畫眼睛（從目前的眼睛開始改）。")));
        AddLabeled("嘴巴", WithButton(_mouth, DrawButton("自己畫…", DrawKind.Mouth, "用像素編輯器畫嘴巴（從目前的嘴巴開始改）。")));

        Section(DecorationKind.Pattern, "花紋", "會跟著身體一起變形；換身體顏色後，用到外框和身體色階的部分會自動配合。");
        AddFull(DrawButton("自己畫一個花紋…", DrawKind.Pattern, "畫一個新的花紋，再用滑桿調位置。"));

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
        AddFull(DrawButton("自己畫…", DrawKind.Inner, "畫身體裡飄來飄去的小東西（會取代原本的）。"));

        Section(DecorationKind.Accessory, "配件", "頭上的嫩芽、冰晶、繞著轉的星星…。可以同時戴好幾個，用滑桿調位置。");
        AddFull(DrawButton("自己畫一個配件…", DrawKind.Accessory, "畫一個新的配件（預設戴在頭上，走路時會跟著晃）。"));
        Section(DecorationKind.Ambient, "特效", "平常會自己冒出來的東西。");
        AddFull(DrawButton("自己畫一個特效…", DrawKind.Effect, "畫一個會自己冒出來的特效（可以畫好幾格變成小動畫）。"));

        Title("改畫或拿掉");
        Note("這隻寵物身上的東西都可以用像素編輯器改畫。繼承來的（例如品種本來的配件）不會被改到：改好的樣子存在這隻寵物自己的檔案裡。");
        _targets = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        _redraw = new Button { Text = "改畫…", AutoSize = true, Margin = new Padding(0, 2, 6, 2) };
        _remove = new Button { Text = "拿掉", AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        _targets.SelectedIndexChanged += (_, _) => UpdateTargetButtons();
        _redraw.Click += (_, _) =>
        {
            if (SelectedTarget is { } t) RequestDraw(d => Drawing.Open(d, t));
        };
        _remove.Click += (_, _) => RemoveTarget();
        _tips.SetToolTip(_remove, "從這隻寵物身上拿掉（眼睛、嘴巴是恢復成原本的樣子）。只有它用到的像素圖和顏色也會一起清掉。");
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        buttons.Controls.Add(_redraw);
        buttons.Controls.Add(_remove);
        AddFull(_targets);
        AddFull(buttons);

        AddFull(new Label
        {
            Text = "其他品種的裝飾：需要的像素圖和顏色會自動複製到這隻寵物裡；拿掉時，只有它用到的也會一起清掉。"
                   + "\n自己畫的裝飾存檔後，也會出現在其他寵物的清單裡。",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            MaximumSize = new Size(LogicalToDeviceUnits(340), 0),
            Margin = new Padding(0, 16, 0, 4),
        });
        ResumeLayout(true);
    }

    private Button DrawButton(string text, DrawKind kind, string help)
    {
        var b = new Button { Text = text, AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        b.Click += (_, _) => RequestDraw(d => Drawing.New(d, kind));
        _tips.SetToolTip(b, help);
        _drawButtons.Add(b);
        return b;
    }

    private static Control WithButton(Control editor, Button button)
    {
        var p = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, Margin = new Padding(0), Anchor = AnchorStyles.Left | AnchorStyles.Right };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        button.Margin = new Padding(6, 0, 0, 0);
        p.Controls.Add(editor, 0, 0);
        p.Controls.Add(button, 1, 0);
        return p;
    }

    private void RequestDraw(Func<PetDraft, Drawing> start)
    {
        if (_draft == null || _readOnly) return;
        DrawRequested?.Invoke(start);
    }

    private DrawingTarget? SelectedTarget
        => _targets is { SelectedIndex: >= 0 } c && c.SelectedIndex < _targetList.Count ? _targetList[c.SelectedIndex] : null;

    private void UpdateTargetButtons()
    {
        bool enabled = _draft != null && !_readOnly;
        var t = SelectedTarget;
        if (_targets != null) _targets.Enabled = enabled && _targetList.Count > 0;
        if (_redraw != null) _redraw.Enabled = enabled && t != null;
        if (_remove != null)
        {
            bool can = false;
            if (enabled && t != null && _draft != null)
                try { can = Drawing.Open(_draft, t).CanRemove(_draft); }
                catch (ArgumentException) { }
            _remove.Enabled = can;
            _remove.Text = t?.Kind is DrawKind.Eyes or DrawKind.Mouth ? "恢復原本的" : "拿掉";
        }
    }

    private void RemoveTarget()
    {
        if (SelectedTarget is not { } t || _draft == null || _readOnly) return;
        if (MessageBox.Show(FindForm(), $"要拿掉「{t.Label}」嗎？", "拿掉", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Edit(d => Drawing.Open(d, t).Remove(d));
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
            var eye = d != null ? FaceStyles.CurrentEyes(d) : null;
            var mouth = d != null ? FaceStyles.CurrentMouth(d) : null;
            int otherEyes = OtherItem(_eyes, _eyeChoices.Count, d != null && eye == null);
            int otherMouth = OtherItem(_mouth, _mouthChoices.Count, d != null && mouth == null);
            _eyes.SelectedIndex = eye != null ? _eyeChoices.IndexOf(eye) : otherEyes;
            _mouth.SelectedIndex = mouth != null ? _mouthChoices.IndexOf(mouth) : otherMouth;
            foreach (var b in _drawButtons) b.Enabled = enabled;
            RefreshTargets(d);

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

    /// <summary>不是內建樣式的眼睛、嘴巴（自己畫的、品種特有的）：清單最後多一項「其他樣子」。回傳它的位置（沒有 = -1）。</summary>
    private static int OtherItem(ComboBox combo, int styles, bool other)
    {
        const string text = "（自己畫的／其他樣子）";
        if (other && combo.Items.Count == styles) combo.Items.Add(text);
        else if (!other && combo.Items.Count > styles) combo.Items.RemoveAt(styles);
        return other ? styles : -1;
    }

    private void RefreshTargets(PetDraft? d)
    {
        if (_targets == null) return;
        var list = d != null ? Drawing.Existing(d) : Array.Empty<DrawingTarget>();
        if (!list.SequenceEqual(_targetList))
        {
            var keep = SelectedTarget;
            _targetList.Clear();
            _targetList.AddRange(list);
            _targets.BeginUpdate();
            _targets.Items.Clear();
            _targets.Items.AddRange(list.Select(t => (object)t.Label).ToArray());
            _targets.EndUpdate();
            int i = keep == null ? -1 : _targetList.FindIndex(t => t.Kind == keep.Kind && t.Key == keep.Key && t.Index == keep.Index);
            _targets.SelectedIndex = i >= 0 ? i : _targetList.Count > 0 ? 0 : -1;
        }
        UpdateTargetButtons();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    private sealed record Item(Decoration Deco, ButtonBase Box);
    private sealed record ParamRow(Decoration Deco, DecorationParam Param, Label Label, NumberEditor Editor);
}

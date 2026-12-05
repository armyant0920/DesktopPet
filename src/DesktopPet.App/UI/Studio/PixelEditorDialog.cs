using DesktopPet.Core.Editing;

namespace DesktopPet.App.UI.Studio;

/// <summary>
/// 像素編輯器：自己畫眼睛、嘴巴、花紋、身體裡的東西、配件、特效。
/// 用調色盤的顏色一格一格點；每畫一筆就寫進寵物（右邊的預覽和工作室的預覽馬上更新），
/// 按「取消」回到打開之前的樣子。邏輯都在 Core（<see cref="Drawing"/>、<see cref="PixelArt"/>），這裡只負責畫面。
/// </summary>
internal sealed class PixelEditorDialog : Form
{
    private readonly PetDraft _draft;
    private readonly Drawing _drawing;
    private readonly DraftCheckpoint _checkpoint;
    private readonly UndoHistory<DrawingState> _history = new(s => s) { Limit = 200 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 300 };
    private readonly PixelCanvasBox _canvas;
    private readonly FlowLayoutPanel _frameBar;
    private readonly FlowLayoutPanel _swatches;
    private readonly PreviewBox _preview;
    private readonly ComboBox _clips;
    private readonly Label _coords;
    private readonly Dictionary<PixelTool, CheckBox> _tools = new();
    private readonly CheckBox _mirror;
    private readonly CheckBox _onion = new() { Text = "顯示前一格", AutoSize = true, Checked = true, Margin = new Padding(10, 8, 0, 0) };
    private readonly CheckBox _autoBlink = new() { Text = "半閉、閉上自動產生", AutoSize = true, Margin = new Padding(10, 8, 0, 0) };
    private readonly Button _undo, _redo;
    private readonly NumericUpDown _width, _height;
    private readonly System.Windows.Forms.Timer _applyTimer = new() { Interval = 120 };
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 60 };
    private readonly List<Image> _thumbs = new();
    private int _frame;
    private DrawingState? _beforeStroke;
    private bool _changed;
    private bool _loading;
    private bool _closingOk;

    public PixelEditorDialog(PetDraft draft, Drawing drawing)
    {
        _draft = draft;
        _drawing = drawing;
        _checkpoint = draft.Checkpoint();

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"像素編輯器 - {(drawing.IsNew ? "畫新的" : "改畫")}{drawing.Title}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1000, 660);
        MinimumSize = new Size(840, 560);
        ShowInTaskbar = false;
        MinimizeBox = false;
        KeyPreview = true;

        // ── 左：工具 ──
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8, 8, 4, 8) };
        AddTool(tools, PixelTool.Pen, "畫筆", "B", "左鍵畫、右鍵擦掉。");
        AddTool(tools, PixelTool.Eraser, "橡皮擦", "E", "擦掉（變透明）。");
        AddTool(tools, PixelTool.Fill, "油漆桶", "G", "把相連的同一種顏色整片換掉。");
        AddTool(tools, PixelTool.Line, "直線", "L", "按住拖曳，放開時畫一條直線。");
        AddTool(tools, PixelTool.Picker, "滴管", "I", "點一下，挑畫布上的顏色。");
        _mirror = new CheckBox { Text = "左右對稱（M）", AutoSize = true, Margin = new Padding(0, 10, 0, 4) };
        _tips.SetToolTip(_mirror, "畫一邊，另一邊自動畫上（以畫布的中線為軸）。");
        tools.Controls.Add(_mirror);
        tools.Controls.Add(Separator());
        _undo = SmallButton(tools, "復原（Ctrl+Z）", Undo);
        _redo = SmallButton(tools, "重做（Ctrl+Y）", Redo);
        tools.Controls.Add(Separator());
        SmallButton(tools, "左右翻轉", () => DoFrame(a => a.FlipX()));
        SmallButton(tools, "上下翻轉", () => DoFrame(a => a.FlipY()));
        var move = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        move.Controls.Add(Arrow("↑", 0, -1), 1, 0);
        move.Controls.Add(Arrow("←", -1, 0), 0, 1);
        move.Controls.Add(Arrow("↓", 0, 1), 1, 1);
        move.Controls.Add(Arrow("→", 1, 0), 2, 1);
        tools.Controls.Add(new Label { Text = "整張移動一格", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
        tools.Controls.Add(move);
        SmallButton(tools, "清除這一格", () => DoFrame(a => a.ClearAll()));
        tools.Controls.Add(Separator());
        tools.Controls.Add(new Label { Text = "畫布大小（寬 × 高）", AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
        _width = new NumericUpDown { Minimum = 1, Maximum = PixelArt.MaxSize, Width = 52 };
        _height = new NumericUpDown { Minimum = 1, Maximum = PixelArt.MaxSize, Width = 52 };
        var size = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        size.Controls.Add(_width);
        size.Controls.Add(new Label { Text = "×", AutoSize = true, Margin = new Padding(2, 6, 2, 0) });
        size.Controls.Add(_height);
        tools.Controls.Add(size);
        _tips.SetToolTip(size, "內容會跟著十字（對齊點）走；縮小時超出的部分會被裁掉。");

        // ── 中：影格、畫布、顏色 ──
        _frameBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 4) };
        _canvas = new PixelCanvasBox { Dock = DockStyle.Fill, ColorOf = ColorOf };
        _swatches = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        var hint = new Label
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Text = drawing.ReferenceHint,
            Padding = new Padding(0, 4, 0, 0),
        };
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 8, 4, 4) };
        center.Controls.Add(_canvas);
        center.Controls.Add(_frameBar);
        center.Controls.Add(_swatches);
        center.Controls.Add(hint);

        // ── 右：設定與預覽 ──
        var settings = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding(0, 0, 0, 8) };
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        BuildSettings(settings);
        _preview = new PreviewBox { Dock = DockStyle.Fill, Font = Font };
        _clips = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        _clips.Dock = DockStyle.Fill;
        var previewTitle = new Label { Text = "預覽（寵物的樣子會即時更新）", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 8, 0, 2) };
        var settingsScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0) };
        settingsScroll.Controls.Add(settings);
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(4, 8, 8, 4) };
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.Controls.Add(settingsScroll, 0, 0);
        right.Controls.Add(previewTitle, 0, 1);
        right.Controls.Add(_preview, 0, 2);
        right.Controls.Add(_clips, 0, 3);

        // ── 下：座標、確定、取消 ──
        _coords = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = SystemColors.GrayText };
        var ok = new Button { Text = "確定", AutoSize = true, MinimumSize = new Size(90, 30), Dock = DockStyle.Right };
        var cancel = new Button { Text = "取消", AutoSize = true, MinimumSize = new Size(90, 30), Dock = DockStyle.Right, DialogResult = DialogResult.Cancel };
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8) };
        bottom.Controls.Add(_coords);
        bottom.Controls.Add(ok);
        bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        bottom.Controls.Add(cancel);
        CancelButton = cancel;

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(tools, 0, 0);
        grid.Controls.Add(center, 1, 0);
        grid.Controls.Add(right, 2, 0);
        Controls.Add(grid);
        Controls.Add(bottom);
        ResumeLayout(false);
        PerformLayout();

        // ── 事件 ──
        _canvas.StrokeStarting += () => _beforeStroke = _drawing.Snapshot();
        _canvas.Edited += () =>
        {
            if (_drawing.Kind == DrawKind.Eyes && _frame == 0 && _drawing.AutoBlink) _drawing.Refresh();
            ScheduleApply();
        };
        _canvas.StrokeEnded += changed =>
        {
            if (changed && _beforeStroke != null)
            {
                _history.Save(_beforeStroke);
                _changed = true;
                RefreshFrames();
                ApplyNow();
            }
            _beforeStroke = null;
            UpdateUndo();
        };
        _canvas.Picked += k =>
        {
            SelectInk(k);
            SelectTool(k == PixelArt.Clear ? PixelTool.Eraser : PixelTool.Pen);
        };
        _canvas.HoverChanged += c => _coords.Text = c is { } p
            ? $"格子 ({p.X}, {p.Y})　相對十字 ({p.X - Current.Art.PivotX:+0;-0;0}, {p.Y - Current.Art.PivotY:+0;-0;0})　{InkName(Current.Art[p.X, p.Y])}"
            : "";
        _mirror.CheckedChanged += (_, _) => { _canvas.Mirror = _mirror.Checked; _canvas.Invalidate(); };
        _onion.CheckedChanged += (_, _) => ShowFrame(_frame);
        _autoBlink.Checked = drawing.AutoBlink;
        _autoBlink.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _drawing.AutoBlink = _autoBlink.Checked;
            _changed = true;
            _drawing.Refresh();
            RefreshFrames();
            ShowFrame(_frame);
            ApplyNow();
        };
        _tips.SetToolTip(_autoBlink, "眨眼用的半閉、閉上由睜開的樣子自動產生（和內建的眼睛一樣的做法）。取消勾選就可以自己畫。");
        _width.ValueChanged += (_, _) => ResizeCanvas();
        _height.ValueChanged += (_, _) => ResizeCanvas();
        _clips.SelectedIndexChanged += (_, _) => { if (_clips.SelectedItem is ClipChoice c) _preview.Play(c.Name); };
        _applyTimer.Tick += (_, _) => ApplyNow();
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            _preview.SetDefinition(_draft.Definition);
        };
        _draft.Changed += OnDraftChanged;
        ok.Click += (_, _) => Finish();

        // ── 開始 ──
        _loading = true;
        _width.Value = drawing.CanvasWidth;
        _height.Value = drawing.CanvasHeight;
        _loading = false;
        FillClips();
        BuildSwatches();
        SelectInk(DefaultInk());
        SelectTool(PixelTool.Pen);
        RefreshFrames();
        ShowFrame(0);
        UpdateUndo();
        _preview.SetDefinition(_draft.Definition);
    }

    private DrawingFrame Current => _drawing.Frames[Math.Clamp(_frame, 0, _drawing.Frames.Count - 1)];

    // ───────── 工具列 ─────────

    private void AddTool(FlowLayoutPanel parent, PixelTool tool, string label, string key, string help)
    {
        var b = new CheckBox
        {
            Text = $"{label}（{key}）",
            Appearance = Appearance.Button,
            AutoSize = false,
            Size = new Size(126, 28),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 0, 3),
        };
        b.Click += (_, _) => SelectTool(tool);
        _tips.SetToolTip(b, help);
        parent.Controls.Add(b);
        _tools[tool] = b;
    }

    private void SelectTool(PixelTool tool)
    {
        _canvas.Tool = tool;
        foreach (var (t, b) in _tools) b.Checked = t == tool;
        UpdateSwatchSelection();
    }

    private Button SmallButton(FlowLayoutPanel parent, string text, Action click)
    {
        var b = new Button { Text = text, Size = new Size(126, 26), Margin = new Padding(0, 0, 0, 3) };
        b.Click += (_, _) => click();
        parent.Controls.Add(b);
        return b;
    }

    private Button Arrow(string text, int dx, int dy)
    {
        var b = new Button { Text = text, Size = new Size(36, 26), Margin = new Padding(1) };
        b.Click += (_, _) => DoFrame(a => a.Shift(dx, dy));
        return b;
    }

    private static Label Separator() => new() { AutoSize = false, Height = 2, Width = 126, BorderStyle = BorderStyle.Fixed3D, Margin = new Padding(0, 6, 0, 6) };

    // ───────── 右邊的設定 ─────────

    private void BuildSettings(TableLayoutPanel t)
    {
        void Row(string label, Control editor, string help = "")
        {
            var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) };
            editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(l, 0, t.RowCount);
            t.Controls.Add(editor, 1, t.RowCount);
            t.RowCount++;
            if (help.Length > 0)
            {
                _tips.SetToolTip(l, help);
                _tips.SetToolTip(editor, help);
            }
        }
        void Full(Control c)
        {
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c, 0, t.RowCount++);
            t.SetColumnSpan(c, 2);
        }
        NumberEditor Number(string label, double min, double max, bool integer, double value, Action<double> set, string help = "")
        {
            var ed = new NumberEditor(new Field(label, "", integer ? FieldKind.Integer : FieldKind.Number, min, max)) { Value = value };
            ed.ValueCommitted += v => Setting(() => set(v));
            Row(label, ed, help);
            return ed;
        }
        ComboBox Choice((string Id, string Label)[] items, string current, Action<string> set, string label, string help = "")
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            c.Items.AddRange(items.Select(i => (object)i.Label).ToArray());
            c.SelectedIndex = Math.Max(0, Array.FindIndex(items, i => i.Id == current));
            c.SelectedIndexChanged += (_, _) => Setting(() => set(items[c.SelectedIndex].Id));
            Row(label, c, help);
            return c;
        }

        Full(new Label
        {
            Text = (_drawing.IsNew ? "畫新的" : "改畫") + _drawing.Title,
            AutoSize = true,
            Font = new Font(Font.FontFamily, Font.Size * 1.15f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 6),
        });
        if (_drawing.HasLabel)
        {
            var name = new TextBox { Text = _drawing.Label };
            name.TextChanged += (_, _) => Setting(() => _drawing.Label = name.Text.Trim().Length > 0 ? name.Text.Trim() : _drawing.Title);
            Row("名稱", name, "存檔後，其他寵物的「裝飾」分頁也會列出它（用這個名字）。");
        }
        switch (_drawing.Kind)
        {
            case DrawKind.Eyes:
                Full(Note("只換平常的眼睛（眨眼也會用到）；開心、驚訝、睡覺時的表情不變。兩隻眼睛用同一張。"));
                break;
            case DrawKind.Mouth:
                Full(Note("只換平常的嘴巴；張嘴、打哈欠等表情不變。"));
                break;
            case DrawKind.Pattern:
                Number("左右位置", -1, 1, false, _drawing.X, v => _drawing.X = v, "-1 = 最左邊、0 = 中間、1 = 最右邊（以半個身寬為單位）。");
                Number("高度", 0, 1, false, _drawing.Y, v => _drawing.Y = v, "0 = 腳邊、1 = 頭頂。小心不要蓋到臉。");
                Full(Note("花紋會跟著身體一起變形，只畫在身體裡面。"));
                break;
            case DrawKind.Inner:
                Choice(Drawing.InnerMotions, _drawing.Motion, v => _drawing.Motion = v, "動作", "往上冒：像泡泡；原地閃爍：會依序播放每一格。");
                Number("同時有幾個", 1, 12, true, _drawing.Count, v => _drawing.Count = (int)v);
                Full(Note("一隻寵物只能有一種「身體裡的東西」：原本的會被換掉。往上冒的會隨機挑一格的樣子（可以畫大小不同的泡泡）。"));
                break;
            case DrawKind.Accessory:
                Choice(Drawing.Anchors, _drawing.Anchor, v => _drawing.Anchor = v, "接在");
                Number("左右位置", -14, 14, true, _drawing.X, v => _drawing.X = v, "往右是正數（面向右邊時）。");
                Number("高低", -10, 10, true, _drawing.Y, v => _drawing.Y = v, "越大越高；負數會埋進身體一點。");
                var tilt = new CheckBox { Text = "走路時跟著傾斜", AutoSize = true, Checked = _drawing.AutoTilt };
                tilt.CheckedChanged += (_, _) => Setting(() => _drawing.AutoTilt = tilt.Checked);
                _tips.SetToolTip(tilt, "自動畫左右傾斜的兩張：移動時配件慢半拍、往後歪。");
                Full(tilt);
                break;
            case DrawKind.Effect:
            {
                var motions = Drawing.EffectMotions.Select(m => (m.Id, m.Label)).ToList();
                if (_drawing.Motion == Drawing.KeepMotion) motions.Insert(0, (Drawing.KeepMotion, "保持原本的動作"));
                Choice(motions.ToArray(), _drawing.Motion, v => _drawing.Motion = v, "動作");
                Number("多久冒一次（秒）", 0.2, 20, false, _drawing.Every, v => _drawing.Every = v, "平均幾秒冒一次（會在這附近隨機）。");
                Number("一次冒幾個", 1, 6, true, _drawing.Count, v => _drawing.Count = (int)v);
                var play = new Button { Text = "試放一次", AutoSize = true };
                play.Click += (_, _) =>
                {
                    ApplyNow();
                    _preview.SetDefinition(_draft.Definition);
                    if (_drawing.EffectName is { } fx) _preview.SpawnFx(fx);
                };
                Full(play);
                Full(Note("有好幾格時會依序播放（像小動畫）。"));
                break;
            }
        }
    }

    private Label Note(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = SystemColors.GrayText,
        MaximumSize = new Size(280, 0),
        Margin = new Padding(0, 4, 0, 4),
    };

    private void Setting(Action set)
    {
        if (_loading) return;
        set();
        _changed = true;
        ScheduleApply();
    }

    // ───────── 影格 ─────────

    private void RefreshFrames()
    {
        _frameBar.SuspendLayout();
        foreach (Control c in _frameBar.Controls.Cast<Control>().ToList())
        {
            _frameBar.Controls.Remove(c);
            if (c != _onion && c != _autoBlink) c.Dispose();
        }
        foreach (var img in _thumbs) img.Dispose();
        _thumbs.Clear();

        bool many = _drawing.Frames.Count > 1 || _drawing.CanAddFrames;
        if (many)
        {
            int thumb = LogicalToDeviceUnits(30);
            for (int i = 0; i < _drawing.Frames.Count; i++)
            {
                var f = _drawing.Frames[i];
                var img = PixelCanvasBox.Thumbnail(f.Art, ColorOf, thumb);
                _thumbs.Add(img);
                int index = i;
                var b = new CheckBox
                {
                    Appearance = Appearance.Button,
                    Image = img,
                    Text = f.Label + (f.Derived ? "（自動）" : ""),
                    TextImageRelation = TextImageRelation.ImageAboveText,
                    AutoSize = true,
                    MinimumSize = new Size(64, 0),
                    Checked = i == _frame,
                    Margin = new Padding(0, 0, 4, 0),
                };
                b.Click += (_, _) => ShowFrame(index);
                _frameBar.Controls.Add(b);
            }
        }
        if (_drawing.CanAddFrames)
        {
            var add = new Button { Text = "＋ 加一格", AutoSize = true, Margin = new Padding(8, 8, 2, 0), Enabled = _drawing.Frames.Count < _drawing.MaxFrames };
            add.Click += (_, _) => Do(() => _frame = _drawing.AddFrame(_frame, copy: false));
            var dup = new Button { Text = "複製這格", AutoSize = true, Margin = new Padding(2, 8, 2, 0), Enabled = add.Enabled };
            dup.Click += (_, _) => Do(() => _frame = _drawing.AddFrame(_frame, copy: true));
            var del = new Button { Text = "刪掉這格", AutoSize = true, Margin = new Padding(2, 8, 2, 0), Enabled = _drawing.Frames.Count > 1 };
            del.Click += (_, _) => Do(() =>
            {
                _drawing.RemoveFrame(_frame);
                _frame = Math.Min(_frame, _drawing.Frames.Count - 1);
            });
            _frameBar.Controls.Add(add);
            _frameBar.Controls.Add(dup);
            _frameBar.Controls.Add(del);
            _frameBar.Controls.Add(_onion);
            _tips.SetToolTip(_onion, "畫第 2 格以後，淡淡地顯示前一格，方便對齊。");
        }
        if (_drawing.Kind == DrawKind.Eyes) _frameBar.Controls.Add(_autoBlink);
        _frameBar.ResumeLayout(true);
    }

    private void ShowFrame(int index)
    {
        _frame = Math.Clamp(index, 0, _drawing.Frames.Count - 1);
        var f = Current;
        _canvas.Art = f.Art;
        _canvas.ReadOnly = f.Derived;
        _canvas.Onion = _onion.Checked && _drawing.CanAddFrames && _frame > 0 ? _drawing.Frames[_frame - 1].Art : null;
        foreach (var (b, i) in _frameBar.Controls.OfType<CheckBox>().Where(c => c != _onion && c != _autoBlink).Select((b, i) => (b, i)))
            b.Checked = i == _frame;
        _coords.Text = f.Derived ? "這一格是自動產生的（取消勾選「半閉、閉上自動產生」就可以自己畫）。" : "";
        _canvas.Invalidate();
    }

    // ───────── 顏色 ─────────

    private Color? ColorOf(char key)
        => _drawing.ColorOf(_draft, key) is { } c ? Color.FromArgb(unchecked((int)c)) : null;

    private string InkName(char key) => key == PixelArt.Clear ? "透明" : $"「{key}」";

    private char DefaultInk()
    {
        // 畫布上用最多的顏色；空白的畫布：眼睛、嘴巴用 E，其他用外框色
        var counts = _drawing.Frames.SelectMany(f => Enumerable.Range(0, f.Art.Width * f.Art.Height).Select(i => f.Art[i % f.Art.Width, i / f.Art.Width]))
            .Where(c => c != PixelArt.Clear).GroupBy(c => c).OrderByDescending(g => g.Count()).FirstOrDefault();
        return counts?.Key ?? (_drawing.Kind is DrawKind.Eyes or DrawKind.Mouth ? 'E' : 'K');
    }

    private void BuildSwatches()
    {
        _swatches.SuspendLayout();
        foreach (Control c in _swatches.Controls.Cast<Control>().ToList())
        {
            _swatches.Controls.Remove(c);
            c.Dispose();
        }
        Control? last = null;
        void Group(string text)
        {
            if (last != null) _swatches.SetFlowBreak(last, true);
            var l = new Label { Text = text, AutoSize = false, Width = 54, Height = 22, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 1, 2, 1) };
            _swatches.Controls.Add(l);
            last = l;
        }
        Group("透明");
        var clear = new Swatch(PixelArt.Clear, null);
        clear.Click += (_, _) => SelectTool(PixelTool.Eraser);
        _tips.SetToolTip(clear, "透明（橡皮擦）。右鍵在畫布上也可以擦掉。");
        _swatches.Controls.Add(clear);
        last = clear;
        string? group = null;
        foreach (var s in _drawing.Swatches(_draft))
        {
            if (s.Group != group) Group(group = s.Group);
            var sw = new Swatch(s.Key, Color.FromArgb(unchecked((int)s.Color)));
            var key = s.Key;
            sw.Click += (_, _) =>
            {
                SelectInk(key);
                if (_canvas.Tool is PixelTool.Eraser or PixelTool.Picker) SelectTool(PixelTool.Pen);
            };
            if (_drawing.IsNewColor(key)) sw.DoubleClick += (_, _) => EditNewColor(key);
            _tips.SetToolTip(sw, $"「{s.Key}」 {Core.Graphics.Argb.ToHex(s.Color)}" + (s.Hint.Length > 0 ? "\n" + s.Hint : "")
                                 + (_drawing.IsNewColor(key) ? "\n雙擊可以改顏色" : ""));
            _swatches.Controls.Add(sw);
            last = sw;
        }
        var add = new Button { Text = "＋ 新增顏色…", AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
        add.Click += (_, _) => AddColor();
        _tips.SetToolTip(add, "加一個調色盤裡沒有的顏色（只會存用到的）。");
        _swatches.Controls.Add(add);
        _swatches.ResumeLayout(true);
        SelectInk(_canvas.Ink);
    }

    private void SelectInk(char key)
    {
        if (key != PixelArt.Clear) _canvas.Ink = key;
        UpdateSwatchSelection();
    }

    /// <summary>橡皮擦時框住「透明」，其他工具框住目前的顏色。</summary>
    private void UpdateSwatchSelection()
    {
        bool erasing = _canvas.Tool == PixelTool.Eraser;
        foreach (var s in _swatches.Controls.OfType<Swatch>())
            s.Selected = erasing ? s.Key == PixelArt.Clear : s.Key == _canvas.Ink;
    }

    private void AddColor()
    {
        using var dlg = new ColorDialog { FullOpen = true, AnyColor = true };
        if (ColorOf(_canvas.Ink) is { } cur) dlg.Color = Color.FromArgb(255, cur);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            char k = _drawing.AddColor(_draft, 0xFF000000u | ((uint)dlg.Color.ToArgb() & 0xFFFFFFu));
            BuildSwatches();
            SelectInk(k);
            SelectTool(PixelTool.Pen);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void EditNewColor(char key)
    {
        using var dlg = new ColorDialog { FullOpen = true, AnyColor = true };
        if (ColorOf(key) is { } cur) dlg.Color = Color.FromArgb(255, cur);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _drawing.SetNewColor(key, 0xFF000000u | ((uint)dlg.Color.ToArgb() & 0xFFFFFFu));
        _changed = true;
        BuildSwatches();
        RefreshFrames();
        _canvas.Invalidate();
        ApplyNow();
    }

    // ───────── 修改、復原 ─────────

    /// <summary>整張的修改（翻轉、移動、清除、加減影格）：先記下來給復原用。</summary>
    private void Do(Action change)
    {
        _history.Save(_drawing.Snapshot());
        change();
        _changed = true;
        AfterChange();
    }

    /// <summary>改目前這一格（自動產生的影格不能改）。</summary>
    private void DoFrame(Action<PixelArt> change)
    {
        if (Current.Derived) return;
        Do(() => change(Current.Art));
    }

    private void Undo()
    {
        if (_history.Undo(_drawing.Snapshot()) is not { } s) return;
        _drawing.Restore(s);
        _changed = true;
        AfterChange();
    }

    private void Redo()
    {
        if (_history.Redo(_drawing.Snapshot()) is not { } s) return;
        _drawing.Restore(s);
        _changed = true;
        AfterChange();
    }

    private void AfterChange()
    {
        _drawing.Refresh();
        _loading = true;
        _width.Value = _drawing.CanvasWidth;
        _height.Value = _drawing.CanvasHeight;
        _loading = false;
        RefreshFrames();
        ShowFrame(_frame);
        UpdateUndo();
        ApplyNow();
    }

    private void ResizeCanvas()
    {
        if (_loading) return;
        int w = (int)_width.Value, h = (int)_height.Value;
        if (w == _drawing.CanvasWidth && h == _drawing.CanvasHeight) return;
        Do(() => _drawing.Resize(w, h));
    }

    private void UpdateUndo()
    {
        _undo.Enabled = _history.CanUndo;
        _redo.Enabled = _history.CanRedo;
    }

    // ───────── 寫進寵物、預覽 ─────────

    private void ScheduleApply()
    {
        if (!_applyTimer.Enabled) _applyTimer.Start();
    }

    private void ApplyNow()
    {
        _applyTimer.Stop();
        try { _drawing.Apply(_draft); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log.Warn("像素編輯器：" + ex.Message);
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void OnDraftChanged()
    {
        if (!_previewTimer.Enabled) _previewTimer.Start();
    }

    private void FillClips()
    {
        _clips.Items.Add(new ClipChoice(PreviewBox.ShowreelName, "輪播常用動作"));
        if (_draft.Definition is { } def)
            foreach (var name in def.Animations.Keys.OrderBy(ClipNames.Order).ThenBy(n => n, StringComparer.Ordinal))
                _clips.Items.Add(new ClipChoice(name, ClipNames.Label(name)));
        string want = _drawing.Kind == DrawKind.Accessory ? "walk" : "idle";
        _clips.SelectedItem = _clips.Items.Cast<ClipChoice>().FirstOrDefault(c => c.Name == want) ?? _clips.Items[0];
    }

    private void Finish()
    {
        // 什麼都沒改：不寫（不然寵物會被標成「有還沒存檔的修改」）
        if (_changed || _applyTimer.Enabled) ApplyNow();
        if (_drawing.IsNew && _drawing.IsBlank)
        {
            _draft.Rollback(_checkpoint);
            MessageBox.Show(this, "什麼都還沒畫，所以沒有加上去。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        _closingOk = true;
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closingOk)
        {
            if (_changed && MessageBox.Show(this, "放棄這次畫的東西？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _applyTimer.Stop();
            _draft.Rollback(_checkpoint);
            DialogResult = DialogResult.Cancel;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _draft.Changed -= OnDraftChanged;
        _applyTimer.Stop();
        _previewTimer.Stop();
        base.OnFormClosed(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.Z:
                Undo();
                return true;
            case Keys.Control | Keys.Y:
            case Keys.Control | Keys.Shift | Keys.Z:
                Redo();
                return true;
        }
        if (!TypingInField())
        {
            switch (keyData)
            {
                case Keys.B: SelectTool(PixelTool.Pen); return true;
                case Keys.E: SelectTool(PixelTool.Eraser); return true;
                case Keys.G: SelectTool(PixelTool.Fill); return true;
                case Keys.L: SelectTool(PixelTool.Line); return true;
                case Keys.I: SelectTool(PixelTool.Picker); return true;
                case Keys.M: _mirror.Checked = !_mirror.Checked; return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>正在輸入框裡打字（快速鍵讓給輸入框）。</summary>
    private bool TypingInField()
    {
        Control? c = ActiveControl;
        while (c is ContainerControl { ActiveControl: { } inner } && c is not UpDownBase) c = inner;
        return c is TextBoxBase or UpDownBase or ComboBox;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
            _applyTimer.Dispose();
            _previewTimer.Dispose();
            foreach (var img in _thumbs) img.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record ClipChoice(string Name, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>調色盤的一格。</summary>
    private sealed class Swatch : Control
    {
        private bool _selected;

        public Swatch(char key, Color? color)
        {
            Key = key;
            SwatchColor = color;
            Size = new Size(24, 24);
            Margin = new Padding(1);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.StandardDoubleClick, true);
            Cursor = Cursors.Hand;
        }

        public char Key { get; }
        public Color? SwatchColor { get; }

        [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = new Rectangle(3, 3, Width - 6, Height - 6);
            // 棋盤格（看得出半透明、透明）
            using (var light = new SolidBrush(Color.White))
            using (var dark = new SolidBrush(Color.FromArgb(0xCC, 0xCF, 0xD6)))
            {
                g.FillRectangle(light, r);
                int h = r.Width / 2;
                g.FillRectangle(dark, r.Left, r.Top, h, r.Height / 2);
                g.FillRectangle(dark, r.Left + h, r.Top + r.Height / 2, r.Width - h, r.Height - r.Height / 2);
            }
            if (SwatchColor is { } c)
            {
                using var b = new SolidBrush(c);
                g.FillRectangle(b, r);
            }
            else
            {
                using var x = new Pen(Color.FromArgb(0xD0, 0x30, 0x40), 2);
                g.DrawLine(x, r.Left, r.Bottom, r.Right, r.Top);
            }
            using var border = new Pen(_selected ? Color.FromArgb(0x1A, 0x73, 0xE8) : Color.FromArgb(0x80, 0x80, 0x88), _selected ? 3 : 1);
            if (_selected) g.DrawRectangle(border, 1, 1, Width - 3, Height - 3);
            else g.DrawRectangle(border, r.Left - 1, r.Top - 1, r.Width + 1, r.Height + 1);
        }
    }
}

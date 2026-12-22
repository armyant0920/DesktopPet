using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.App.UI;

/// <summary>
/// 工作的小卡：標題、狀態、一句話、詳細內容（最後的回覆、指令的輸出…）、最近的紀錄，以及可以做的事（切過去、知道了、拿掉…）。
/// 點到別的地方就自動收起來（只是藏起來，工作還在；「拿掉這份工作」才會讓寵物放下它）。
/// </summary>
internal sealed class JobCard : Form
{
    private readonly Label _title, _sub, _text;
    private readonly Panel _stateDot;
    private readonly TextBox _detail;
    private readonly FlowLayoutPanel _buttons;
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 400 };
    private string _buttonsKey = "";

    /// <summary>按鈕的說明（滑鼠停在按鈕上時顯示）；null = 沒有說明。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, string?>? Hint { get; init; }

    /// <summary>目前顯示的工作。</summary>
    public string? JobKey { get; private set; }

    public JobCard()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        MinimizeBox = MaximizeBox = false;
        ClientSize = new Size(380, 300);
        MinimumSize = new Size(300, 220);
        Padding = new Padding(10, 8, 10, 8);
        BackColor = Color.FromArgb(255, 253, 246);
        Text = "工作";

        var baseFont = SystemFonts.MessageBoxFont ?? DefaultFont;
        var head = new Panel { Dock = DockStyle.Top, Height = 64 };
        _stateDot = new Panel { Location = new Point(0, 6), Size = new Size(10, 10) };
        _title = new Label
        {
            Location = new Point(16, 0), AutoSize = false, Size = new Size(340, 22), AutoEllipsis = true,
            Font = new Font(baseFont.FontFamily, 11f, FontStyle.Bold), UseMnemonic = false,
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
        };
        _sub = new Label
        {
            Location = new Point(16, 22), AutoSize = false, Size = new Size(340, 18), AutoEllipsis = true,
            ForeColor = Color.FromArgb(120, 110, 90), UseMnemonic = false,
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
        };
        _text = new Label
        {
            Location = new Point(0, 42), AutoSize = false, Size = new Size(356, 20), AutoEllipsis = true, UseMnemonic = false,
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
        };
        head.Controls.AddRange(new Control[] { _stateDot, _title, _sub, _text });

        _detail = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            BackColor = Color.White, Font = new Font(FontFamily.GenericMonospace, 9f),
        };
        _buttons = new FlowLayoutPanel
        {
            // 按鈕多的時候（流程）換到下一行，不要被切掉
            Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = true, Padding = new Padding(0, 6, 0, 0),
        };
        Controls.Add(_detail);
        Controls.Add(_buttons);
        Controls.Add(head);
        ResumeLayout(true);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    /// <summary>剛打開的時間（<see cref="Environment.TickCount64"/>）與這次打開後有沒有把焦點拿回來過。</summary>
    private long _shownAt;
    private bool _regrabbed;

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // 剛打開就失去焦點：通常是打開它的選單、寵物視窗關閉時把焦點拿回去了，不是你點了別的地方。拿回來一次，不要一打開就收起來
        if (Environment.TickCount64 - _shownAt < 600 && !_regrabbed)
        {
            _regrabbed = true;
            BeginInvoke(() => { if (Visible) Activate(); });
            return;
        }
        // 點到別的地方：收起來（按鈕的動作可能已經把焦點交給別的視窗）
        BeginInvoke(() => { if (!ContainsFocus) Hide(); });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 關掉 = 藏起來，下次再用
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    /// <summary>顯示（或更新）某份工作。<paramref name="near"/> = 放在這個點旁邊（第一次顯示時）。</summary>
    public void ShowJob(Job job, string? petName, IReadOnlyList<(string Label, Action Act)> actions, Point? near)
    {
        bool fresh = JobKey != job.Key || !Visible;
        JobKey = job.Key;
        Text = KindName(job.Kind);
        _title.Text = job.Title;
        _stateDot.BackColor = JobBubble.StateColor(job.State);
        var since = Ago(DateTime.Now - job.StateSince);
        _sub.Text = $"{Job.StateName(job.State)}（{since}）"
            + (job.Seen && job.Pending == false && job.State is JobState.NeedsYou or JobState.Done or JobState.Failed ? "・看過了" : "")
            + (petName != null ? $"・{petName}負責" : job.Dismissed ? "・你先放下了（有新消息會再叫你）" : "・還沒有寵物負責");
        _text.Text = job.Text ?? "";
        var detail = Normalize(job.Detail);
        var history = string.Join("\r\n", job.History.Reverse().Take(15)
            .Select(h => $"{h.Time:HH:mm:ss}  {Job.StateName(h.State),-3}  {h.Text}"));
        var text = (detail.Length > 0 ? detail + "\r\n\r\n" : "") + "── 紀錄 ──\r\n" + history;
        if (_detail.Text != text)
        {
            _detail.Text = text;
            _detail.SelectionStart = 0;
            _detail.ScrollToCaret();
        }

        var key = string.Join("|", actions.Select(a => a.Label));
        if (key != _buttonsKey || fresh)
        {
            _buttonsKey = key;
            foreach (var old in _buttons.Controls.Cast<Control>().ToList()) { _tips.SetToolTip(old, null); old.Dispose(); }
            // RightToLeft：第一個按鈕在最右邊
            foreach (var (label, act) in actions)
            {
                var b = new Button { Text = label, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 0, 6, 0), UseMnemonic = false };
                if (Hint?.Invoke(label) is { Length: > 0 } hint) _tips.SetToolTip(b, hint);
                b.Click += (_, _) =>
                {
                    try { act(); }
                    catch (Exception ex) { Log.Error("小卡按鈕：" + label, ex); }
                };
                _buttons.Controls.Add(b);
            }
        }

        if (!Visible)
        {
            if (near is { } p)
            {
                var work = Screen.FromPoint(p).WorkingArea;
                int x = Math.Clamp(p.X - Width / 2, work.Left + 4, Math.Max(work.Left + 4, work.Right - Width - 4));
                int y = p.Y - Height - 8;
                if (y < work.Top + 4) y = Math.Min(work.Bottom - Height - 4, p.Y + 8);
                Location = new Point(x, y);
            }
            Show();
        }
        if (fresh)
        {
            _shownAt = Environment.TickCount64;
            _regrabbed = false;
            Activate();
        }
    }

    private static string Normalize(string? s)
        => string.IsNullOrEmpty(s) ? "" : s.Replace("\r\n", "\n").Replace("\n", "\r\n").TrimEnd();

    public static string KindName(JobKind k) => k switch
    {
        JobKind.ClaudeCode => "Claude Code",
        JobKind.Web => "claude.ai",
        JobKind.Watch => "瀏覽器盯哨",
        JobKind.Command => "指令",
        JobKind.Timer => "計時",
        JobKind.Flow => "流程",
        JobKind.Memory => "記憶體",
        JobKind.Reminder => "提醒",
        _ => "回報",
    };

    public static string Ago(TimeSpan t)
        => t.TotalSeconds < 60 ? "剛剛"
            : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} 分鐘前"
            : t.TotalHours < 24 ? $"{(int)t.TotalHours} 小時前"
            : $"{(int)t.TotalDays} 天前";
}

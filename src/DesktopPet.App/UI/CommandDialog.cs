using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.App.UI;

/// <summary>
/// 「幫我跑指令」：寵物在背景執行一個指令（建置、測試、備份腳本…），跑完回報結果；也可以每隔幾分鐘跑一次。
/// 看起來有風險的指令（刪除、覆寫、關機…）會標出來：每次執行前都要再問一次，而且不能自動重複。
/// </summary>
internal sealed class CommandDialog : Form
{
    private readonly TextBox _command, _folder;
    private readonly NumericUpDown _repeat, _timeout;
    private readonly ComboBox _notify;
    private readonly Label _risk;

    /// <summary>按了「執行」（true）或「只儲存」（false）。</summary>
    public bool RunNow { get; private set; }

    public AppSettings.CommandJob Result => new()
    {
        Command = _command.Text.Trim(),
        Folder = string.IsNullOrWhiteSpace(_folder.Text) ? null : _folder.Text.Trim(),
        RepeatMinutes = Risky ? 0 : (int)_repeat.Value,
        TimeoutMinutes = (int)_timeout.Value,
        Notify = _notify.SelectedIndex switch { 1 => "failed", 2 => "changed", _ => "always" },
    };

    private bool Risky => CommandSafety.Risks(_command.Text).Count > 0;

    public CommandDialog(string petName, AppSettings.CommandJob? current)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"讓{petName}幫你跑指令";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = true;
        TopMost = true;
        ClientSize = new Size(540, 350);
        Padding = new Padding(12);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 7, AutoSize = false };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 6, 0) };

        var intro = new Label
        {
            Text = $"{petName}會在背景執行（不開視窗），跑完告訴你結果；輸出可以在小卡裡看。\n"
                + "在 Windows 用 cmd 執行，例如：dotnet test、npm run build、git pull；\n"
                + "也可以按「程式或腳本…」選一個 .bat、.ps1、.py、.exe，指令會自動填好。",
            AutoSize = true, MaximumSize = new Size(510, 0), Padding = new Padding(0, 0, 0, 8),
        };
        grid.Controls.Add(intro, 0, 0);
        grid.SetColumnSpan(intro, 3);

        _command = new TextBox { Dock = DockStyle.Fill, Text = current?.Command ?? "" };
        var pick = new Button { Text = "程式或腳本…", AutoSize = true };
        pick.Click += (_, _) => PickFile();
        grid.Controls.Add(L("指令"), 0, 1);
        grid.Controls.Add(_command, 1, 1);
        grid.Controls.Add(pick, 2, 1);

        _folder = new TextBox { Dock = DockStyle.Fill, Text = current?.Folder ?? "", PlaceholderText = "（空白 = 使用者資料夾）" };
        var browse = new Button { Text = "選擇…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "在哪個資料夾執行", UseDescriptionForTitle = true };
            if (Directory.Exists(_folder.Text)) dlg.SelectedPath = _folder.Text;
            if (dlg.ShowDialog(this) == DialogResult.OK) _folder.Text = dlg.SelectedPath;
        };
        grid.Controls.Add(L("資料夾"), 0, 2);
        grid.Controls.Add(_folder, 1, 2);
        grid.Controls.Add(browse, 2, 2);

        var repeatRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        _repeat = new NumericUpDown { Minimum = 0, Maximum = 1440, Width = 70, Value = Math.Clamp(current?.RepeatMinutes ?? 0, 0, 1440) };
        repeatRow.Controls.Add(_repeat);
        repeatRow.Controls.Add(new Label { Text = "分鐘一次（0 = 只在你叫牠的時候跑）", AutoSize = true, Padding = new Padding(4, 6, 0, 0) });
        grid.Controls.Add(L("重複"), 0, 3);
        grid.Controls.Add(repeatRow, 1, 3);
        grid.SetColumnSpan(repeatRow, 2);

        var timeoutRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        _timeout = new NumericUpDown { Minimum = 1, Maximum = 600, Width = 70, Value = Math.Clamp(current?.TimeoutMinutes ?? 30, 1, 600) };
        timeoutRow.Controls.Add(_timeout);
        timeoutRow.Controls.Add(new Label { Text = "分鐘還沒跑完就停止", AutoSize = true, Padding = new Padding(4, 6, 0, 0) });
        grid.Controls.Add(L("最多"), 0, 4);
        grid.Controls.Add(timeoutRow, 1, 4);
        grid.SetColumnSpan(timeoutRow, 2);

        _notify = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
        _notify.Items.AddRange(new object[] { "每次跑完都叫我", "失敗的時候才叫我", "輸出和上次不一樣時叫我" });
        _notify.SelectedIndex = current?.Notify switch { "failed" => 1, "changed" => 2, _ => 0 };
        grid.Controls.Add(L("叫我"), 0, 5);
        grid.Controls.Add(_notify, 1, 5);
        grid.SetColumnSpan(_notify, 2);

        _risk = new Label { AutoSize = true, MaximumSize = new Size(510, 0), ForeColor = Color.FromArgb(190, 70, 20), Padding = new Padding(0, 8, 0, 0) };
        grid.Controls.Add(_risk, 0, 6);
        grid.SetColumnSpan(_risk, 3);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "只儲存", AutoSize = true };
        var run = new Button { Text = "執行", AutoSize = true };
        save.Click += (_, _) => Finish(false);
        run.Click += (_, _) => Finish(true);
        buttons.Controls.AddRange(new Control[] { cancel, save, run });

        Controls.Add(grid);
        Controls.Add(buttons);
        AcceptButton = run;
        CancelButton = cancel;
        _command.TextChanged += (_, _) => UpdateRisk();
        UpdateRisk();
        ResumeLayout(true);
    }

    /// <summary>選一個程式或腳本：自動填好執行它的指令，資料夾設成它所在的資料夾。</summary>
    private void PickFile()
    {
        var patterns = string.Join(";", CommandRunner.RunnableExtensions.Select(e => "*" + e));
        using var dlg = new OpenFileDialog
        {
            Title = "選擇要執行的程式或腳本",
            Filter = $"程式和腳本（{patterns}）|{patterns}|所有檔案|*.*",
            CheckFileExists = true,
        };
        if (Directory.Exists(_folder.Text)) dlg.InitialDirectory = _folder.Text;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (CommandRunner.ForFile(dlg.FileName) is not { } command)
        {
            MessageBox.Show(this, "不知道怎麼執行這種檔案。可以選 " + string.Join("、", CommandRunner.RunnableExtensions) + "，或自己輸入指令。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _command.Text = command;
        _folder.Text = Path.GetDirectoryName(dlg.FileName) ?? "";
    }

    private void UpdateRisk()
    {
        var risks = CommandSafety.Risks(_command.Text);
        _repeat.Enabled = risks.Count == 0;
        _risk.Text = risks.Count == 0
            ? ""
            : "⚠ 這個指令可能" + string.Join("、", risks.Select(r => r.StartsWith("會", StringComparison.Ordinal) ? r[1..] : r))
              + "。\n每次執行前都會再問你一次，而且不能自動重複。不確定的話請不要執行。";
    }

    private void Finish(bool run)
    {
        if (string.IsNullOrWhiteSpace(_command.Text))
        {
            MessageBox.Show(this, "請輸入要執行的指令。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var folder = Environment.ExpandEnvironmentVariables(_folder.Text.Trim());
        if (folder.Length > 0 && !Directory.Exists(folder))
        {
            MessageBox.Show(this, "找不到資料夾：" + folder, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        RunNow = run;
        DialogResult = DialogResult.OK;
        Close();
    }
}

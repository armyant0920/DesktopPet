using DesktopPet.Core.Features.Flows;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.App.UI;

/// <summary>流程的一個步驟：一個指令（你的腳本、程式、API 呼叫），寵物照順序執行。</summary>
internal sealed class FlowStepDialog : Form
{
    private readonly TextBox _name, _command, _folder;
    private readonly NumericUpDown _timeout;
    private readonly CheckBox _always;
    private readonly Label _risk, _hint;
    private readonly IReadOnlyCollection<string> _known;

    public FlowStep Result => new()
    {
        Name = _name.Text.Trim(),
        Command = _command.Text.Trim(),
        Folder = string.IsNullOrWhiteSpace(_folder.Text) ? null : _folder.Text.Trim(),
        TimeoutMinutes = (int)_timeout.Value,
        Always = _always.Checked,
    };

    /// <param name="known">已知的參數名稱（內建的，用來提醒打錯字；::pet set 的名稱要執行時才知道）。</param>
    public FlowStepDialog(FlowStep? current, int index, IReadOnlyCollection<string> known)
    {
        _known = known;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"步驟 {index + 1}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(600, 470);
        Padding = new Padding(12);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 9 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 6, 0) };

        _name = new TextBox { Dock = DockStyle.Fill, Text = current?.Name ?? "", PlaceholderText = "例如：搬檔、寫入結果、通知（空白 = 步驟 " + (index + 1) + "）" };
        grid.Controls.Add(L("名稱"), 0, 0);
        grid.Controls.Add(_name, 1, 0);
        grid.SetColumnSpan(_name, 2);

        _command = new TextBox { Dock = DockStyle.Fill, Text = current?.Command ?? "" };
        var pick = new Button { Text = "程式或腳本…", AutoSize = true };
        pick.Click += (_, _) => PickFile();
        grid.Controls.Add(L("指令"), 0, 1);
        grid.Controls.Add(_command, 1, 1);
        grid.Controls.Add(pick, 2, 1);

        _folder = new TextBox { Dock = DockStyle.Fill, Text = current?.Folder ?? "", PlaceholderText = "（空白 = 盯著的資料夾；沒有的話是使用者資料夾）" };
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

        var timeoutRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        _timeout = new NumericUpDown { Minimum = 0, Maximum = 24 * 60, Width = 70, Value = Math.Clamp(current?.TimeoutMinutes ?? 30, 0, 24 * 60) };
        timeoutRow.Controls.Add(_timeout);
        timeoutRow.Controls.Add(new Label { Text = "分鐘還沒跑完就停止，算失敗（0 = 不限）", AutoSize = true, Padding = new Padding(4, 6, 0, 0) });
        grid.Controls.Add(L("最多"), 0, 3);
        grid.Controls.Add(timeoutRow, 1, 3);
        grid.SetColumnSpan(timeoutRow, 2);

        _always = new CheckBox
        {
            Text = "前面的步驟失敗了也執行（例如寫入結果、通知；用 {status} 知道成功還是失敗）",
            AutoSize = true, Checked = current?.Always ?? false, Padding = new Padding(0, 4, 0, 0),
        };
        grid.Controls.Add(_always, 0, 4);
        grid.SetColumnSpan(_always, 3);

        var vars = new Label
        {
            Text = FlowDialog.VarsHelp, AutoSize = true, MaximumSize = new Size(570, 0),
            ForeColor = Color.FromArgb(80, 80, 90), Padding = new Padding(0, 8, 0, 0),
        };
        grid.Controls.Add(vars, 0, 5);
        grid.SetColumnSpan(vars, 3);

        _hint = new Label { AutoSize = true, MaximumSize = new Size(570, 0), ForeColor = Color.FromArgb(110, 100, 80), Padding = new Padding(0, 6, 0, 0) };
        grid.Controls.Add(_hint, 0, 6);
        grid.SetColumnSpan(_hint, 3);

        _risk = new Label { AutoSize = true, MaximumSize = new Size(570, 0), ForeColor = Color.FromArgb(190, 70, 20), Padding = new Padding(0, 6, 0, 0) };
        grid.Controls.Add(_risk, 0, 7);
        grid.SetColumnSpan(_risk, 3);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "確定", AutoSize = true };
        ok.Click += (_, _) => Finish();
        buttons.Controls.AddRange(new Control[] { cancel, ok });

        Controls.Add(grid);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        _command.TextChanged += (_, _) => UpdateNotes();
        _folder.TextChanged += (_, _) => UpdateNotes();
        UpdateNotes();
        ResumeLayout(true);
    }

    private void PickFile()
    {
        var patterns = string.Join(";", CommandRunner.RunnableExtensions.Select(e => "*" + e));
        using var dlg = new OpenFileDialog
        {
            Title = "選擇要執行的程式或腳本",
            Filter = $"程式和腳本（{patterns}）|{patterns}|所有檔案|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (CommandRunner.ForFile(dlg.FileName) is not { } command)
        {
            MessageBox.Show(this, "不知道怎麼執行這種檔案。可以選 " + string.Join("、", CommandRunner.RunnableExtensions) + "，或自己輸入指令。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // 參數接在後面：例如 "C:\scripts\move.bat" "{folder}" {run}
        _command.Text = command;
        _command.Focus();
        _command.SelectionStart = _command.Text.Length;
        if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
    }

    private void UpdateNotes()
    {
        var command = _command.Text.Trim();
        var notes = new List<string>();
        if (FlowVars.Unknown(command, _known) is { Count: > 0 } unknown)
            notes.Add("ⓘ " + string.Join("、", unknown.Select(u => "{" + u + "}")) + " 不是內建的參數：要由前面的步驟印出 ::pet set 名稱=值，不然執行時會原樣留著。");
        if (command.Length > 0)
        {
            try
            {
                var folder = Environment.ExpandEnvironmentVariables(_folder.Text.Trim());
                if (folder.Length == 0 || !Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
                var path = exeDir.Length > 0 ? CommandRunner.PathWith(exeDir) : Environment.GetEnvironmentVariable("PATH");
                if (Executables.Hint(command, path, Environment.GetEnvironmentVariable("PATHEXT"), folder) is { } hint) notes.Add("ⓘ " + hint);
            }
            catch { }
        }
        _hint.Text = string.Join("\n", notes);
        var risks = CommandSafety.Risks(command);
        _risk.Text = risks.Count == 0
            ? ""
            : "⚠ 這個指令可能" + string.Join("、", risks.Select(r => r.StartsWith("會", StringComparison.Ordinal) ? r[1..] : r))
              + "。\n流程自動開始時不會執行它（會叫你來確認）；你手動執行時每次都會先問。\n"
              + "要讓流程自動跑，請把這些動作寫進腳本檔（.bat、.ps1…），這裡只寫「執行這個腳本」。";
    }

    private void Finish()
    {
        if (string.IsNullOrWhiteSpace(_command.Text))
        {
            MessageBox.Show(this, "請輸入要執行的指令。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var folder = _folder.Text.Trim();
        // 資料夾裡有 {參數} 的話執行時才知道，不檢查
        if (folder.Length > 0 && !folder.Contains('{') && !Directory.Exists(Environment.ExpandEnvironmentVariables(folder)))
        {
            MessageBox.Show(this, "找不到資料夾：" + folder, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}

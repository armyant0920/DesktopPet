using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.App.UI;

/// <summary>
/// 連接 Claude Code：在 ~/.claude/settings.json 加上 hooks（Claude Code 有動靜時執行 <c>DesktopPet.exe signal claude-code</c>）。
/// 先給你看會加上什麼；寫入前備份原本的檔案；只動我們自己的項目，你原本的設定原封不動。也可以一鍵移除。
/// </summary>
internal sealed class ClaudeHooksDialog : Form
{
    private readonly string _file;
    private readonly string _exe;
    private readonly Label _status;
    private readonly TextBox _preview;
    private readonly Button _install, _remove;

    public static string SettingsFile
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public ClaudeHooksDialog(string exePath)
    {
        _file = SettingsFile;
        _exe = exePath;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "連接 Claude Code";
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        MinimizeBox = false;
        ClientSize = new Size(620, 480);
        MinimumSize = new Size(480, 360);
        Padding = new Padding(12);

        var intro = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = 92,
            Text = "連接之後，每個 Claude Code 的 session 會交給一隻有空的寵物看著：\n"
                + "　做事中 → 寵物專心工作；要你核准、等你回答 → 寵物跳起來叫你；做完 → 寵物開心地抱著結果。\n"
                + "點寵物就切到那個終端機視窗。只會送出狀態與簡短的文字，不會傳到網路上。\n\n"
                + $"會在 {_file} 加上以下設定（原本的檔案會先備份）：",
        };
        _status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 26, Font = new Font(Font, FontStyle.Bold) };
        _preview = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font(FontFamily.GenericMonospace, 9f), BackColor = Color.White,
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40, Padding = new Padding(0, 6, 0, 0) };
        var close = new Button { Text = "關閉", AutoSize = true, DialogResult = DialogResult.Cancel };
        _install = new Button { Text = "連接", AutoSize = true };
        _remove = new Button { Text = "移除連接", AutoSize = true };
        var open = new Button { Text = "打開設定檔", AutoSize = true };
        _install.Click += (_, _) => Apply(install: true);
        _remove.Click += (_, _) => Apply(install: false);
        open.Click += (_, _) =>
        {
            if (File.Exists(_file)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_file) { UseShellExecute = true });
        };
        buttons.Controls.AddRange(new Control[] { close, _install, _remove, open });

        Controls.Add(_preview);
        Controls.Add(_status);
        Controls.Add(intro);
        Controls.Add(buttons);
        CancelButton = close;
        ResumeLayout(true);
        Refresh2();
    }

    /// <summary>讀設定檔：不存在 = 空的；看不懂（不是 JSON、有註解…）= null 並說明。</summary>
    private JsonObject? Read(out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(_file)) return new JsonObject();
            var text = File.ReadAllText(_file);
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            if (JsonNode.Parse(text) is JsonObject o) return o;
            problem = "設定檔的內容不是 JSON 物件";
        }
        catch (JsonException ex) { problem = "設定檔不是標準的 JSON（" + ex.Message + "）"; }
        catch (Exception ex) { problem = ex.Message; }
        return null;
    }

    private void Refresh2()
    {
        var settings = Read(out var problem);
        if (settings == null)
        {
            _status.Text = "⚠ 沒辦法讀 " + _file + "：" + problem + "。請先修好或手動加上 hooks。";
            _status.ForeColor = Color.FromArgb(190, 70, 20);
            _install.Enabled = _remove.Enabled = false;
            _preview.Text = Show(ClaudeHooks.Install(new JsonObject(), _exe));
            return;
        }
        bool installed = ClaudeHooks.IsInstalled(settings, _exe);
        bool ours = HasOurs(settings);
        _status.ForeColor = installed ? Color.FromArgb(40, 140, 70) : Color.FromArgb(80, 70, 50);
        _status.Text = installed ? "✔ 已經連接了" : ours ? "已經連接，但 DesktopPet 換了位置：按「連接」更新" : "還沒有連接";
        _install.Text = installed ? "重新連接" : "連接";
        _remove.Enabled = ours;
        _install.Enabled = true;
        var hooksOnly = new JsonObject { ["hooks"] = ClaudeHooks.Install(new JsonObject(), _exe)["hooks"]!.DeepClone() };
        _preview.Text = Show(hooksOnly).Replace("\n", "\r\n");
    }

    private static bool HasOurs(JsonObject settings)
        => settings["hooks"] is JsonObject hooks && hooks.Any(kv => kv.Value is JsonArray groups
            && groups.OfType<JsonObject>().Any(g => g["hooks"] is JsonArray hs && hs.Any(ClaudeHooks.IsOurs)));

    private static string Show(JsonNode n) => n.ToJsonString(Pretty);

    private void Apply(bool install)
    {
        var settings = Read(out var problem);
        if (settings == null)
        {
            MessageBox.Show(this, "沒辦法讀設定檔：" + problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var updated = install ? ClaudeHooks.Install(settings, _exe) : ClaudeHooks.Uninstall(settings);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            string? backup = null;
            if (File.Exists(_file))
            {
                backup = _file + $".desktoppet-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                File.Copy(_file, backup, overwrite: false);
            }
            var tmp = _file + ".desktoppet.tmp";
            File.WriteAllText(tmp, Show(updated) + Environment.NewLine);
            File.Move(tmp, _file, overwrite: true);
            Log.Info((install ? "已連接 Claude Code：" : "已移除 Claude Code 的連接：") + _file + (backup != null ? "（備份：" + backup + "）" : ""));
            MessageBox.Show(this,
                (install
                    ? "已經連接好了！\n\n開著的 Claude Code 會自動讀到新的設定（如果沒有反應，重新開一個 session）。\n送出一個指令試試看：會有一隻寵物開始專心工作。"
                    : "已經移除了。你原本的其他設定都還在。")
                + (backup != null ? "\n\n原本的設定檔備份在：\n" + backup : ""),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Log.Error("寫入 Claude Code 設定檔", ex);
            MessageBox.Show(this, "寫入失敗：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        Refresh2();
    }
}

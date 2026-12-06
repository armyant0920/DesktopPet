using DesktopPet.App.Platform;
using DesktopPet.Core.Features.Flows;

namespace DesktopPet.App.UI;

/// <summary>
/// 金鑰：API 的 Token、密碼。用 Windows 加密存在這台電腦，HTTP 步驟寫 {secret:名稱} 拿；
/// 看不到存過的值（只能換掉或移除），匯出流程時不會帶出去。
/// </summary>
internal sealed class SecretsDialog : Form
{
    private readonly ListBox _list;
    private readonly TextBox _name, _value;

    /// <summary>最後存起來或選的金鑰（關掉時給 HTTP 步驟用）。</summary>
    public string? Chosen { get; private set; }

    /// <param name="value">先填好的值（例如原本直接寫在步驟裡的 Token）。</param>
    public SecretsDialog(string? select = null, string? value = null)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "金鑰";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(520, 400);
        Padding = new Padding(12);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 6 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 6, 0) };

        var about = new Label
        {
            Text = "API 的 Token、密碼存在這裡，步驟裡寫 {secret:名稱}。用 Windows 加密存在這台電腦（只有你的帳號解得開），"
                 + "不寫進 flows.json，匯出、分享流程時不會帶出去。存過的值看不到，只能換掉或移除。",
            AutoSize = true, MaximumSize = new Size(490, 0), ForeColor = Color.FromArgb(80, 80, 90), Padding = new Padding(0, 0, 0, 6),
        };
        grid.Controls.Add(about, 0, 0);
        grid.SetColumnSpan(about, 3);

        _list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        _list.DoubleClick += (_, _) =>
        {
            if (_list.SelectedItem is string)
            {
                DialogResult = DialogResult.OK;
                Close();
            }
        };
        var remove = new Button { Text = "移除", AutoSize = true, Anchor = AnchorStyles.Top };
        remove.Click += (_, _) => Remove();
        grid.Controls.Add(_list, 0, 1);
        grid.SetColumnSpan(_list, 2);
        grid.Controls.Add(remove, 2, 1);

        _name = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "名稱，例如 erp" };
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItem is string n)
            {
                _name.Text = n;
                Chosen = n;
            }
        };
        grid.Controls.Add(L("名稱"), 0, 2);
        grid.Controls.Add(_name, 1, 2);
        grid.SetColumnSpan(_name, 2);

        _value = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, Text = value ?? "", PlaceholderText = "Token、密碼…" };
        var show = new CheckBox { Text = "顯示", AutoSize = true, Anchor = AnchorStyles.Left };
        show.CheckedChanged += (_, _) => _value.UseSystemPasswordChar = !show.Checked;
        grid.Controls.Add(L("值"), 0, 3);
        grid.Controls.Add(_value, 1, 3);
        grid.Controls.Add(show, 2, 3);

        var save = new Button { Text = "存起來", AutoSize = true, Anchor = AnchorStyles.Right };
        save.Click += (_, _) => Save();
        grid.Controls.Add(save, 2, 4);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        var close = new Button { Text = "關閉", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.Add(close);

        Controls.Add(grid);
        Controls.Add(buttons);
        CancelButton = close;
        Reload(select);
        if (select != null && _list.SelectedItem == null) _name.Text = select;
        ResumeLayout(true);
    }

    private void Reload(string? select)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var n in SecretStore.Names()) _list.Items.Add(n);
        _list.EndUpdate();
        var hit = _list.Items.Cast<string>().FirstOrDefault(n => n.Equals(select, StringComparison.OrdinalIgnoreCase));
        if (hit != null) _list.SelectedItem = hit;
    }

    private void Save()
    {
        var name = _name.Text.Trim();
        if (!HttpTemplate.IsSecretName(name))
        {
            MessageBox.Show(this, "請輸入名稱（60 個字以內，不能有大括號）。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_value.Text.Length == 0)
        {
            MessageBox.Show(this, "請輸入值。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (SecretStore.Has(name) && MessageBox.Show(this, $"要換掉金鑰「{name}」嗎？用到它的步驟都會改用新的值。", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try
        {
            SecretStore.Set(name, _value.Text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "存不起來：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _value.Clear();
        Chosen = name;
        Reload(name);
    }

    private void Remove()
    {
        if (_list.SelectedItem is not string name) return;
        if (MessageBox.Show(this, $"要移除金鑰「{name}」嗎？用到它的步驟會沒辦法送出，直到你再存一次。", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        SecretStore.Remove(name);
        if (Chosen == name) Chosen = null;
        Reload(null);
        _name.Clear();
    }
}

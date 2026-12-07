using Microsoft.Data.Sqlite;
using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>Add / edit a connection profile and test it before saving.</summary>
public sealed class ConnectionForm : Form
{
    private readonly TextBox _name = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _provider = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _connectionString = new() { Dock = DockStyle.Fill, Multiline = true, Height = 90, ScrollBars = ScrollBars.Vertical };
    private readonly Label _hint = new() { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Ui.Muted };
    private readonly Button _browse = Ui.Button("浏览…");
    private readonly Button _test = Ui.Button("测试连接");
    private readonly Button _ok = Ui.Button("保存");
    private readonly Button _cancel = Ui.Button("取消");

    private readonly ConnectionInfo _original;
    private string _lastSample = string.Empty;

    public ConnectionForm(ConnectionInfo? existing = null)
    {
        _original = existing?.Clone() ?? new ConnectionInfo { Name = "新连接", Provider = DbProviderKind.Sqlite };

        Text = existing is null ? "新建连接" : "编辑连接";
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(620, 300);
        MinimumSize = new Size(560, 280);
        ShowInTaskbar = false;

        foreach (var provider in ProviderCatalog.All)
        {
            _provider.Items.Add(provider);
        }

        BuildLayout();
        LoadExisting();
    }

    public ConnectionInfo? Result { get; private set; }

    private void BuildLayout()
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 5,
            Padding = new Padding(14),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        table.Controls.Add(Ui.Caption("名称"), 0, 0);
        table.Controls.Add(_name, 1, 0);

        var providerRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        _provider.Width = 220;
        providerRow.Controls.Add(_provider);
        providerRow.Controls.Add(_browse);
        table.Controls.Add(Ui.Caption("类型"), 0, 1);
        table.Controls.Add(providerRow, 1, 1);

        table.Controls.Add(Ui.Caption("连接字符串"), 0, 2);
        table.Controls.Add(_connectionString, 1, 2);

        table.Controls.Add(new Label(), 0, 3);
        table.Controls.Add(_hint, 1, 3);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false,
        };
        buttons.Controls.Add(_ok);
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_test);
        table.Controls.Add(buttons, 0, 4);
        table.SetColumnSpan(buttons, 2);

        Controls.Add(table);
        AcceptButton = _ok;
        CancelButton = _cancel;

        _provider.SelectedIndexChanged += (_, _) => OnProviderChanged();
        _browse.Click += (_, _) => BrowseSqliteFile();
        _test.Click += async (_, _) => await TestAsync();
        _ok.Click += (_, _) => Save();
        _cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
    }

    private void LoadExisting()
    {
        _name.Text = _original.Name;
        _provider.SelectedItem = ProviderCatalog.Get(_original.Provider);
        if (_provider.SelectedItem is null)
        {
            _provider.SelectedIndex = 0;
        }

        var sample = ProviderCatalog.Get(_original.Provider).SampleConnectionString;
        _connectionString.Text = string.IsNullOrWhiteSpace(_original.ConnectionString) ? sample : _original.ConnectionString;
        _lastSample = sample;
        UpdateHint();
    }

    private void OnProviderChanged()
    {
        if (_provider.SelectedItem is not DbProvider provider)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_connectionString.Text) ||
            string.Equals(_connectionString.Text.Trim(), _lastSample, StringComparison.Ordinal))
        {
            _lastSample = provider.SampleConnectionString;
            _connectionString.Text = _lastSample;
        }

        UpdateHint();
    }

    private void UpdateHint()
    {
        if (_provider.SelectedItem is not DbProvider provider)
        {
            return;
        }

        _hint.Text = provider.IsFileBased
            ? "点击“浏览…”选择要打开的 .db / .sqlite 文件，或直接填写 Data Source=<文件路径>。"
            : $"默认端口 {provider.DefaultPort}。示例：{provider.SampleConnectionString}";
        _browse.Enabled = provider.IsFileBased;
    }

    private void BrowseSqliteFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择 SQLite 数据库文件",
            Filter = "SQLite 数据库 (*.db;*.sqlite;*.db3)|*.db;*.sqlite;*.db3|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _connectionString.Text = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = dialog.FileName }.ToString();
            if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text == "新连接")
            {
                _name.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
            }
        }
    }

    private bool ValidateForProvider(DbProvider provider)
    {
        var text = _connectionString.Text.Trim();
        if (text.Length == 0)
        {
            Ui.ShowError(this, "请填写连接字符串。");
            return false;
        }

        if (provider.Kind != DbProviderKind.Sqlite)
        {
            return true;
        }

        string dataSource;
        try
        {
            dataSource = new SqliteConnectionStringBuilder(text).DataSource;
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, "连接字符串无效：" + ex.Message);
            return false;
        }

        if (string.IsNullOrWhiteSpace(dataSource))
        {
            Ui.ShowError(this, "请先选择 SQLite 数据库文件（点击“浏览…”）。");
            return false;
        }

        return true;
    }

    private async Task TestAsync()
    {
        if (_provider.SelectedItem is not DbProvider provider || !ValidateForProvider(provider))
        {
            return;
        }

        _test.Enabled = false;
        try
        {
            await using var connection = provider.CreateConnection(_connectionString.Text);
            await connection.OpenAsync();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = provider.Kind == DbProviderKind.Sqlite ? "SELECT sqlite_version()" : "SELECT 1";
            await cmd.ExecuteScalarAsync();
            Ui.ShowInfo(this, "连接成功。", "测试连接");
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "连接失败");
        }
        finally
        {
            _test.Enabled = true;
        }
    }

    private void Save()
    {
        if (_provider.SelectedItem is not DbProvider provider)
        {
            return;
        }

        if (!ValidateForProvider(provider))
        {
            return;
        }

        Result = new ConnectionInfo
        {
            Id = _original.Id,
            Name = string.IsNullOrWhiteSpace(_name.Text) ? provider.DisplayName : _name.Text.Trim(),
            Provider = provider.Kind,
            ConnectionString = _connectionString.Text.Trim(),
            LastUsedUtc = _original.LastUsedUtc,
        };

        DialogResult = DialogResult.OK;
    }
}

using Microsoft.Data.Sqlite;
using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm
{
    private void LoadConnectionsIntoBox()
    {
        _connectionBox.Items.Clear();
        foreach (var info in _store.Connections)
        {
            _connectionBox.Items.Add(info);
        }

        if (_connectionBox.Items.Count > 0)
        {
            _connectionBox.SelectedIndex = 0;
        }
    }

    /// <summary>Reconnects the last used connection. Returns true when the user should be asked to open a database.</summary>
    private async Task<bool> AutoConnectAsync()
    {
        if (_store.Connections.Count == 0)
        {
            SetRowStatus("还没有连接：点击“打开数据库…”选择 .db 文件，或“连接服务器…”连接数据库服务器。");
            return true;
        }

        var target = _store.Connections.FirstOrDefault(c => c.Id == _store.Settings.LastConnectionId) ?? _store.Connections[0];
        _connectionBox.SelectedItem = target;

        if (target.Provider == DbProviderKind.Sqlite &&
            SqlitePath(target.ConnectionString) is { Length: > 0 } path &&
            !path.Equals(":memory:", StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(path))
        {
            SetRowStatus($"上次使用的数据库文件不存在：{path} —— 请用“打开数据库…”重新选择。");
            return true;
        }

        await ConnectAsync(target, silent: true);
        return false;
    }

    private async Task ToggleConnectionAsync()
    {
        if (IsConnected)
        {
            Disconnect();
            return;
        }

        if (_connectionBox.SelectedItem is ConnectionInfo info)
        {
            await ConnectAsync(info);
        }
        else
        {
            NewConnection();
        }
    }

    private async Task ConnectAsync(ConnectionInfo info, bool silent = false)
    {
        Disconnect();
        SetBusy(true);
        _connectionStatus.Text = $"正在连接 {info.Name}…";

        try
        {
            var provider = ProviderCatalog.Get(info.Provider);
            var connection = provider.CreateConnection(ApplyReadOnly(provider.Kind, info.ConnectionString));
            await connection.OpenAsync();

            _connection = connection;
            _provider = provider;
            _schema = new SchemaService(provider);
            _current = info;
            info.LastUsedUtc = DateTime.UtcNow;
            _store.Settings.LastConnectionId = info.Id;

            try
            {
                _store.SaveSettings();
            }
            catch
            {
                // settings write failures must not block connecting
            }

            await LoadTreeAsync();
            UpdateConnectionUi();
            SetRowStatus($"{provider.DisplayName} · {connection.Database}");
            SelectTab("dataPage");
            SelectFirstObject();
            _ = WarmSqlColumnCacheAsync();
        }
        catch (Exception ex)
        {
            Disconnect();
            if (silent)
            {
                SetRowStatus("自动连接失败：" + ex.Message);
            }
            else
            {
                Ui.ShowError(this, Ui.Describe(ex), "连接失败");
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Selects the first table/view so the grid is never empty right after connecting.</summary>
    private void SelectFirstObject()
    {
        var section = _tree.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Nodes.Count > 0);
        if (section is not null)
        {
            _tree.SelectedNode = section.Nodes[0];
        }
    }

    private void Disconnect()
    {
        _loadCts?.Cancel();
        _queryCts?.Cancel();
        _warmCts?.Cancel();
        HideSqlCompletion();
        _sqlObjects = Array.Empty<DbObjectInfo>();
        _sqlColumnCache.Clear();

        try
        {
            _connection?.Dispose();
        }
        catch
        {
            // closing a broken connection can throw
        }

        _connection = null;
        _schema = null;
        _provider = null;
        _current = null;
        _table = null;
        _pageRows.Clear();
        _rowCount = 0;
        _offset = 0;
        _keyword = null;
        _whereFilter = null;
        _sortColumn = null;
        _sortDescending = false;

        _tree.Nodes.Clear();
        _grid.Columns.Clear();
        _grid.Rows.Clear();
        _columnsGrid.Rows.Clear();
        _indexList.Items.Clear();
        _fkList.Items.Clear();
        _ddlBox.Clear();
        _tableTitle.Text = "未选择表";
        _schemaTitle.Text = "未选择表";
        _schemaInfo.Text = string.Empty;
        _searchBox.Clear();
        _filterBox.Clear();
        _totalLabel.Text = string.Empty;
        _pageInfoLabel.Text = string.Empty;
        _resultTabs.TabPages.Clear();
        _resultSets.Clear();
        _sqlStatus.Text = string.Empty;

        UpdateConnectionUi();
        SetRowStatus(string.Empty);
    }

    private void NewConnection()
    {
        using var dialog = new ConnectionForm();
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } created)
        {
            return;
        }

        _store.Connections.Add(created);
        _store.SaveConnections();
        LoadConnectionsIntoBox();
        _connectionBox.SelectedItem = created;
        _ = ConnectAsync(created);
    }

    private void EditCurrentConnection()
    {
        var target = _current ?? _connectionBox.SelectedItem as ConnectionInfo;
        if (target is null)
        {
            Ui.ShowInfo(this, "请先选择一个连接。");
            return;
        }

        using var dialog = new ConnectionForm(target);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } edited)
        {
            return;
        }

        var index = _store.Connections.FindIndex(c => c.Id == edited.Id);
        if (index >= 0)
        {
            _store.Connections[index] = edited;
        }
        else
        {
            _store.Connections.Add(edited);
        }

        _store.SaveConnections();
        LoadConnectionsIntoBox();
        _connectionBox.SelectedItem = edited;

        if (_current?.Id == edited.Id)
        {
            _ = ConnectAsync(edited);
        }
    }

    private void DeleteCurrentConnection()
    {
        var target = _current ?? _connectionBox.SelectedItem as ConnectionInfo;
        if (target is null)
        {
            return;
        }

        var confirm = MessageBox.Show(this,
            $"确定删除连接“{target.Name}”吗？\r\n（只删除本地保存的连接配置）",
            "删除连接", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        if (_current?.Id == target.Id)
        {
            Disconnect();
        }

        _store.Connections.RemoveAll(c => c.Id == target.Id);
        if (_store.Settings.LastConnectionId == target.Id)
        {
            _store.Settings.LastConnectionId = null;
        }

        _store.SaveConnections();
        _store.SaveSettings();
        LoadConnectionsIntoBox();
        UpdateConnectionUi();
    }

    private async Task OpenSampleDatabaseAsync()
    {
        SetBusy(true);
        SetStatus("正在生成示例数据库…");
        try
        {
            var path = await SampleDatabase.CreateAsync(SampleDatabase.DefaultPath);
            var info = _store.Connections.FirstOrDefault(c =>
                c.Provider == DbProviderKind.Sqlite &&
                string.Equals(SqlitePath(c.ConnectionString), path, StringComparison.OrdinalIgnoreCase));

            if (info is null)
            {
                info = new ConnectionInfo
                {
                    Name = "示例数据库",
                    Provider = DbProviderKind.Sqlite,
                    ConnectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString(),
                };
                _store.Connections.Add(info);
                _store.SaveConnections();
                LoadConnectionsIntoBox();
            }

            _connectionBox.SelectedItem = info;
            await ConnectAsync(info);
            SetRowStatus("示例数据库：" + path);
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "生成示例数据库失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string? SqlitePath(string connectionString)
    {
        try
        {
            return new SqliteConnectionStringBuilder(connectionString).DataSource;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// v4.42.5：只读模式下 SQLite 用 <c>Mode=ReadOnly</c> 物理打开 —— 连误操作都写不进去。
    /// 其它库没有可靠的只读连接，靠 <see cref="EnsureWritable"/> 和 <see cref="SqlGuard"/> 在界面层拦。
    /// </summary>
    private string ApplyReadOnly(DbProviderKind kind, string connectionString)
    {
        if (!_readOnly || kind != DbProviderKind.Sqlite)
        {
            return connectionString;
        }

        try
        {
            var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString)
            {
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
            };
            return builder.ToString();
        }
        catch
        {
            // 连接串解析不了就原样用，别因为只读开关反而连不上库
            return connectionString;
        }
    }

    /// <summary>切换只读保护：写回设置、刷新界面提示；已连接时提醒重新连接才生效。</summary>
    private void ToggleReadOnly()
    {
        var wanted = _readOnlyItem?.Checked ?? true;
        if (wanted == _readOnly)
        {
            return;
        }

        _readOnly = wanted;
        _store.Settings.ReadOnly = wanted;
        try
        {
            _store.SaveSettings();
        }
        catch
        {
            // 设置写失败不影响本次会话
        }

        if (_table is not null)
        {
            // 刷新表信息栏的"只读/可编辑"字样
            _schemaInfo.Text = _readOnly && _table.IsEditable
                ? $"只读模式 · 主键 {string.Join(", ", _table.PrimaryKeyColumns.Select(c => c.Name))}（菜单「数据 → 只读保护」可关闭）"
                : _table.IsEditable
                    ? $"可编辑 · 主键 {string.Join(", ", _table.PrimaryKeyColumns.Select(c => c.Name))}"
                    : "只读（视图或无主键）";
        }

        var tip = wanted
            ? "已开启只读保护：不能改数据。\r\nSQLite 需要重新连接才生效（点「连接」再打开同一个库）。"
            : "已关闭只读保护：现在可以修改数据了。\r\nSQLite 需要重新连接才生效。";
        MessageBox.Show(this, tip, "只读保护", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>写操作入口的统一闸门：只读模式下直接挡掉并说明怎么关。</summary>
    private bool EnsureWritable()
    {
        if (!_readOnly)
        {
            return true;
        }

        MessageBox.Show(this,
            "当前是只读保护模式，不能修改数据。\r\n\r\n要改数据：菜单「数据 → 只读保护」取消勾选，然后重新连接一次。",
            "只读保护", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }
}

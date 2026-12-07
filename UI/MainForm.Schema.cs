using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm
{
    private async Task LoadTreeAsync()
    {
        if (_schema is null || _connection is null)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var objects = await _schema.GetObjectsAsync(_connection);
            _sqlObjects = objects;
            var tables = objects.Where(o => !o.IsView).ToList();
            var views = objects.Where(o => o.IsView).ToList();

            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            AddSection("表", tables, "▦");
            AddSection("视图", views, "◫");
            _tree.EndUpdate();
            SetRowStatus($"共 {tables.Count} 张表、{views.Count} 个视图");
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "读取数据库对象失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void AddSection(string title, List<DbObjectInfo> objects, string icon)
    {
        var section = new TreeNode($"{icon} {title} ({objects.Count})");
        foreach (var obj in objects)
        {
            var node = new TreeNode(obj.DisplayName) { Tag = obj, ToolTipText = obj.DisplayName };
            node.Nodes.Add("…");
            section.Nodes.Add(node);
        }

        _tree.Nodes.Add(section);
        if (objects.Count <= 25)
        {
            section.Expand();
        }
    }

    private async void OnTreeBeforeExpand(object? sender, TreeViewCancelEventArgs e)
    {
        if (e.Node?.Tag is not DbObjectInfo obj || _schema is null || _connection is null)
        {
            return;
        }

        if (e.Node.Nodes.Count != 1 || e.Node.Nodes[0].Text != "…")
        {
            return;
        }

        try
        {
            var details = await _schema.GetTableDetailsAsync(_connection, obj);
            CacheSqlColumns(obj, details.Columns);
            e.Node.Nodes.Clear();
            foreach (var column in details.Columns.OrderBy(c => c.Ordinal))
            {
                var text = $"{column.Name} : {column.DataType}" + (column.IsPrimaryKey ? "  ★" : string.Empty);
                e.Node.Nodes.Add(new TreeNode(text)
                {
                    Tag = column,
                    ToolTipText = column.TypeSummary,
                    ForeColor = column.IsPrimaryKey ? Color.FromArgb(150, 60, 10) : SystemColors.ControlText,
                });
            }

            if (details.Indexes.Count > 0)
            {
                var indexNode = new TreeNode($"索引 ({details.Indexes.Count})");
                foreach (var index in details.Indexes)
                {
                    indexNode.Nodes.Add(new TreeNode(index.ToString()) { ToolTipText = index.ToString() });
                }

                e.Node.Nodes.Add(indexNode);
            }

            if (details.ForeignKeys.Count > 0)
            {
                var fkNode = new TreeNode($"外键 ({details.ForeignKeys.Count})");
                foreach (var fk in details.ForeignKeys)
                {
                    fkNode.Nodes.Add(new TreeNode(fk.ToString()) { ToolTipText = fk.ToString() });
                }

                e.Node.Nodes.Add(fkNode);
            }
        }
        catch (Exception ex)
        {
            e.Node.Nodes.Clear();
            e.Node.Nodes.Add(new TreeNode("读取失败：" + ex.Message));
        }
    }

    private async void OnTreeAfterSelect(object? sender, TreeViewEventArgs e)
    {
        if (e.Node?.Tag is DbObjectInfo obj)
        {
            await LoadTableAsync(obj);
        }
    }

    private void OnTreeDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
    {
        if (e.Node?.Tag is DbObjectInfo)
        {
            SelectTab("dataPage");
        }
    }

    private async Task LoadTableAsync(DbObjectInfo obj)
    {
        if (_schema is null || _connection is null || _provider is null)
        {
            return;
        }

        var token = ++_tableLoadToken;
        SetBusy(true);
        try
        {
            var details = await _schema.GetTableDetailsAsync(_connection, obj);
            CacheSqlColumns(obj, details.Columns);
            if (token != _tableLoadToken)
            {
                return;
            }

            _table = details;
            _offset = 0;
            _keyword = null;
            _whereFilter = null;
            _searchBox.Clear();
            _filterBox.Clear();
            _sortColumn = null;
            _sortDescending = false;

            _tableTitle.Text = details.Object.DisplayName;
            _schemaTitle.Text = details.Object.DisplayName;
            var pkNames = string.Join(", ", details.PrimaryKeyColumns.Select(c => c.Name));
            _schemaInfo.Text = !details.IsEditable
                ? "只读（视图或无主键）"
                : _readOnly
                    ? $"只读模式 · 主键 {pkNames}（菜单「数据 → 只读保护」可关闭）"
                    : $"可编辑 · 主键 {pkNames}";

            RenderSchemaTab(details);
            UpdateConnectionUi();

            var generated = DdlBuilder.Build(_provider, details);
            var native = await _schema.TryGetNativeDdlAsync(_connection, details);
            if (token != _tableLoadToken)
            {
                return;
            }

            _ddlBox.Text = string.IsNullOrWhiteSpace(native) ? generated : native;

            await LoadPageAsync(reset: true);
        }
        catch (Exception ex)
        {
            if (token == _tableLoadToken)
            {
                Ui.ShowError(this, Ui.Describe(ex), "读取表结构失败");
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RenderSchemaTab(TableDetails details)
    {
        _columnsGrid.Rows.Clear();
        foreach (var column in details.Columns.OrderBy(c => c.Ordinal))
        {
            _columnsGrid.Rows.Add(
                column.Name,
                column.DataType,
                column.IsNullable ? "是" : "否",
                column.IsPrimaryKey ? "★" : string.Empty,
                column.DefaultValue ?? string.Empty,
                column.Ordinal);
        }

        _indexList.BeginUpdate();
        _indexList.Items.Clear();
        foreach (var index in details.Indexes)
        {
            var item = new ListViewItem(index.Name);
            item.SubItems.Add(index.IsPrimary ? "PK" : index.IsUnique ? "UNIQUE" : "INDEX");
            item.SubItems.Add(string.Join(", ", index.Columns));
            _indexList.Items.Add(item);
        }

        _indexList.EndUpdate();

        _fkList.BeginUpdate();
        _fkList.Items.Clear();
        foreach (var fk in details.ForeignKeys)
        {
            var item = new ListViewItem(fk.Name);
            item.SubItems.Add(string.Join(", ", fk.Columns));
            item.SubItems.Add(fk.ReferencedTable);
            item.SubItems.Add(string.Join(", ", fk.ReferencedColumns));
            _fkList.Items.Add(item);
        }

        _fkList.EndUpdate();
    }
}

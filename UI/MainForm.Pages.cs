using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm
{
    private TabPage BuildDataPage()
    {
        var page = new TabPage("数据") { Name = "dataPage", Padding = new Padding(4) };
        _tableTitle.Text = "未选择表";

        var row1 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(2, 2, 2, 0) };
        row1.Controls.Add(_tableTitle);
        row1.Controls.Add(new Label { AutoSize = false, Width = 12 });
        row1.Controls.Add(Ui.Caption("关键字"));
        row1.Controls.Add(_searchBox);
        row1.Controls.Add(_searchButton);
        row1.Controls.Add(_clearSearchButton);
        row1.Controls.Add(Ui.Caption("过滤 WHERE"));
        row1.Controls.Add(_filterBox);
        row1.Controls.Add(_applyFilterButton);
        row1.Controls.Add(Ui.Caption("每页"));
        foreach (var size in PageSizes)
        {
            _pageSizeBox.Items.Add(size);
        }

        _pageSizeBox.SelectedItem = PageSizes.Contains(_pageSize) ? _pageSize : 200;
        row1.Controls.Add(_pageSizeBox);

        var row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(2, 2, 2, 2) };
        row2.Controls.Add(_firstButton);
        row2.Controls.Add(_prevButton);
        row2.Controls.Add(_nextButton);
        row2.Controls.Add(_lastButton);
        row2.Controls.Add(_pageInfoLabel);
        row2.Controls.Add(_totalLabel);
        row2.Controls.Add(new Label { AutoSize = false, Width = 16 });
        row2.Controls.Add(_addRowButton);
        row2.Controls.Add(_editRowButton);
        row2.Controls.Add(_deleteRowButton);
        row2.Controls.Add(_exportPageButton);
        row2.Controls.Add(_exportTableButton);

        Ui.Style(_grid);
        _grid.ColumnHeaderMouseClick += OnGridColumnHeaderClick;
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                EditRow();
            }
        };
        _grid.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                await DeleteRowAsync();
            }
            else if (e.KeyCode == Keys.F2)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                EditRow();
            }
            else if (e.KeyCode == Keys.Insert)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                await AddRowAsync();
            }
        };

        _firstButton.Click += async (_, _) => await GoToPageAsync(0);
        _prevButton.Click += async (_, _) => await GoToPageAsync(Math.Max(0, _offset - _pageSize));
        _nextButton.Click += async (_, _) => await GoToPageAsync(_offset + _pageSize);
        _lastButton.Click += async (_, _) => await GoToPageAsync(_rowCount == 0 ? 0 : ((_rowCount - 1) / _pageSize) * _pageSize);
        _searchButton.Click += async (_, _) => await ApplySearchAsync();
        _clearSearchButton.Click += async (_, _) =>
        {
            _searchBox.Clear();
            _keyword = null;
            await LoadPageAsync(reset: true);
        };
        _applyFilterButton.Click += async (_, _) => await ApplyFilterAsync();
        _pageSizeBox.SelectedIndexChanged += async (_, _) =>
        {
            if (_pageSizeBox.SelectedItem is int size && size != _pageSize)
            {
                _pageSize = size;
                _store.Settings.PageSize = size;
                await LoadPageAsync(reset: true);
            }
        };
        _addRowButton.Click += async (_, _) => await AddRowAsync();
        _editRowButton.Click += (_, _) => EditRow();
        _deleteRowButton.Click += async (_, _) => await DeleteRowAsync();
        _exportPageButton.Click += (_, _) => ExportPage();
        _exportTableButton.Click += async (_, _) => await ExportWholeTableAsync();

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        top.Controls.Add(row1, 0, 0);
        top.Controls.Add(row2, 0, 1);

        page.Controls.Add(_grid);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildSchemaPage()
    {
        var page = new TabPage("表结构") { Name = "schemaPage", Padding = new Padding(4) };
        _schemaTitle.Text = "未选择表";

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(4, 4, 4, 2) };
        header.Controls.Add(_schemaTitle);
        header.Controls.Add(_schemaInfo);
        header.Controls.Add(_copyDdlButton);
        _copyDdlButton.Click += (_, _) =>
        {
            if (_ddlBox.TextLength > 0)
            {
                Clipboard.SetText(_ddlBox.Text);
                SetRowStatus("DDL 已复制到剪贴板");
            }
        };

        Ui.Style(_columnsGrid);
        _columnsGrid.Columns.AddRange(
            Ui.Column("name", "列名", 200),
            Ui.Column("type", "类型", 190),
            Ui.Column("nullable", "可空", 70),
            Ui.Column("pk", "主键", 60),
            Ui.Column("default", "默认值", 240),
            Ui.Column("ordinal", "序号", 60));

        var columnsHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Text = "  列定义",
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.PanelBack,
        };

        var topPanel = new Panel { Dock = DockStyle.Fill };
        topPanel.Controls.Add(_columnsGrid);
        topPanel.Controls.Add(columnsHeader);

        var lower = new TabControl { Dock = DockStyle.Fill };

        var indexPage = new TabPage("索引");
        _indexList.Dock = DockStyle.Fill;
        _indexList.BorderStyle = BorderStyle.None;
        _indexList.Columns.Add("name", 240);
        _indexList.Columns.Add("type", 100);
        _indexList.Columns.Add("columns", 360);
        indexPage.Controls.Add(_indexList);

        var fkPage = new TabPage("外键");
        _fkList.Dock = DockStyle.Fill;
        _fkList.BorderStyle = BorderStyle.None;
        _fkList.Columns.Add("name", 220);
        _fkList.Columns.Add("columns", 200);
        _fkList.Columns.Add("refTable", 220);
        _fkList.Columns.Add("refColumns", 200);
        fkPage.Controls.Add(_fkList);

        var ddlPage = new TabPage("DDL");
        ddlPage.Controls.Add(_ddlBox);

        lower.TabPages.Add(indexPage);
        lower.TabPages.Add(fkPage);
        lower.TabPages.Add(ddlPage);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
        };
        ApplySplitterRatio(split, 0.38);
        split.Panel1.Controls.Add(topPanel);
        split.Panel2.Controls.Add(lower);

        page.Controls.Add(split);
        page.Controls.Add(header);
        return page;
    }

    private TabPage BuildSqlPage()
    {
        var page = new TabPage("SQL 查询") { Name = "sqlPage", Padding = new Padding(4) };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(2) };
        bar.Controls.Add(_runButton);
        bar.Controls.Add(_cancelButton);
        bar.Controls.Add(_exportResultButton);
        bar.Controls.Add(_historyButton);
        bar.Controls.Add(_explainButton);
        bar.Controls.Add(_sqlHelpButton);
        bar.Controls.Add(_sqlStatus);

        _runButton.Click += (_, _) => RunSqlFromEditor();
        _cancelButton.Click += (_, _) => CancelQuery();
        _exportResultButton.Click += (_, _) => ExportCurrentResult();
        _historyButton.Click += (_, _) => SelectTab("historyPage");
        _explainButton.Click += (_, _) => ShowSqlExplanation();
        _sqlHelpButton.Click += (_, _) => ShowSqlHelp();

        _sqlBox.Text = "-- 在这里编写 SQL，Ctrl+Enter 或 F5 执行；支持多条语句分号分隔。" + Environment.NewLine +
                       "-- 输入字母会自动补全（Ctrl+Space 手动打开），Ctrl+Shift+E 解释语句，F1 查看语法帮助。" + Environment.NewLine;

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
        };
        ApplySplitterRatio(split, 0.38);
        split.Panel1.Controls.Add(_sqlBox);

        _resultTabs.Dock = DockStyle.Fill;
        split.Panel2.Controls.Add(_resultTabs);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 1 };
        top.Controls.Add(bar, 0, 0);

        page.Controls.Add(split);
        page.Controls.Add(top);
        WireSqlEditor();
        return page;
    }

    private TabPage BuildHistoryPage()
    {
        var page = new TabPage("历史") { Name = "historyPage", Padding = new Padding(4) };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(2) };
        bar.Controls.Add(_loadHistoryButton);
        bar.Controls.Add(_runHistoryButton);
        bar.Controls.Add(_clearHistoryButton);

        _historyList.DoubleClick += (_, _) =>
        {
            LoadHistoryIntoEditor();
            RunSqlFromEditor();
        };
        _loadHistoryButton.Click += (_, _) => LoadHistoryIntoEditor();
        _runHistoryButton.Click += (_, _) =>
        {
            LoadHistoryIntoEditor();
            RunSqlFromEditor();
        };
        _clearHistoryButton.Click += (_, _) =>
        {
            _store.Settings.History.Clear();
            _store.SaveSettings();
            LoadHistoryList();
        };

        page.Controls.Add(_historyList);
        page.Controls.Add(bar);
        return page;
    }

    private void ShowShortcuts()
    {
        var text = string.Join(Environment.NewLine,
            "Ctrl+O          打开 SQLite 数据库文件（也可直接拖入窗口）",
            "Ctrl+N          连接服务器（SQL Server / MySQL / PostgreSQL）",
            "Ctrl+Enter / F5 执行 SQL（SQL 页）",
            "F5              刷新当前表（数据页）",
            "Insert          新增行",
            "F2 / 双击       编辑选中行",
            "Delete          删除选中行",
            "Ctrl+滚轮       网格缩放（系统行为）");
        Ui.ShowInfo(this, text, "快捷键");
    }

    private void ShowAbout()
    {
        var text = "DbViewer 1.0" + Environment.NewLine +
                   "支持 SQLite / SQL Server / MySQL / PostgreSQL 的数据库查看器。" + Environment.NewLine +
                   Environment.NewLine +
                   "设置与连接配置保存在：" + Environment.NewLine +
                   ConnectionStore.AppDataDir;
        Ui.ShowInfo(this, text, "关于 DbViewer");
    }
}

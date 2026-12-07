namespace DbViewer.UI;

public sealed partial class MainForm
{
    private void BuildMenu()
    {
        _menu.Dock = DockStyle.Top;
        _menu.RenderMode = ToolStripRenderMode.System;

        var file = new ToolStripMenuItem("文件(&F)");
        file.DropDownItems.Add(MenuItem("打开数据库文件…", (_, _) => OpenDatabaseFile(), Keys.Control | Keys.O));
        file.DropDownItems.Add(MenuItem("连接服务器…", (_, _) => NewConnection(), Keys.Control | Keys.N));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(MenuItem("编辑当前连接…", (_, _) => EditCurrentConnection()));
        file.DropDownItems.Add(MenuItem("删除当前连接", (_, _) => DeleteCurrentConnection()));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(MenuItem("打开示例数据库", async (_, _) => await OpenSampleDatabaseAsync()));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(MenuItem("退出", (_, _) => Close()));

        var data = new ToolStripMenuItem("数据(&D)");
        data.DropDownItems.Add(MenuItem("刷新 (F5)", (_, _) => _ = LoadPageAsync(reset: false)));
        data.DropDownItems.Add(new ToolStripSeparator());
        data.DropDownItems.Add(MenuItem("新增行 (Insert)", (_, _) => _ = AddRowAsync()));
        data.DropDownItems.Add(MenuItem("编辑行 (F2)", (_, _) => EditRow()));
        data.DropDownItems.Add(MenuItem("删除行 (Delete)", (_, _) => _ = DeleteRowAsync()));
        data.DropDownItems.Add(new ToolStripSeparator());
        data.DropDownItems.Add(MenuItem("导出当前页…", (_, _) => ExportPage()));
        data.DropDownItems.Add(MenuItem("导出整表 CSV…", async (_, _) => await ExportWholeTableAsync()));
        data.DropDownItems.Add(new ToolStripSeparator());
        _readOnlyItem = new ToolStripMenuItem("只读保护（默认开）")
        {
            CheckOnClick = true,
            Checked = _readOnly,
            ToolTipText = "勾着的时候不能改数据：SQLite 直接物理只读，其它库拦写语句",
        };
        _readOnlyItem.Click += (_, _) => ToggleReadOnly();
        data.DropDownItems.Add(_readOnlyItem);

        var query = new ToolStripMenuItem("查询(&Q)");
        query.DropDownItems.Add(MenuItem("执行 (Ctrl+Enter)", (_, _) => RunSqlFromEditor()));
        query.DropDownItems.Add(MenuItem("取消执行", (_, _) => CancelQuery()));
        query.DropDownItems.Add(new ToolStripSeparator());
        query.DropDownItems.Add(MenuItem("解释当前语句 (Ctrl+Shift+E)", (_, _) => ShowSqlExplanation(), Keys.Control | Keys.Shift | Keys.E));
        query.DropDownItems.Add(MenuItem("手动触发补全 (Ctrl+Space)", (_, _) => ShowSqlCompletion(explicitRequest: true)));
        query.DropDownItems.Add(new ToolStripSeparator());
        query.DropDownItems.Add(MenuItem("复制当前 SQL", (_, _) => CopyEditorText()));
        query.DropDownItems.Add(MenuItem("清空编辑器", (_, _) => _sqlBox.Clear()));

        var help = new ToolStripMenuItem("帮助(&H)");
        help.DropDownItems.Add(MenuItem("SQL 语法与快捷键 (F1)", (_, _) => ShowSqlHelp(), Keys.F1));
        help.DropDownItems.Add(MenuItem("快捷键一览", (_, _) => ShowShortcuts()));
        help.DropDownItems.Add(MenuItem("关于 DbViewer", (_, _) => ShowAbout()));

        _menu.Items.AddRange(new ToolStripItem[] { file, data, query, help });
    }

    private static ToolStripMenuItem MenuItem(string text, EventHandler? handler, Keys shortcut = Keys.None)
    {
        var item = new ToolStripMenuItem(text, null, handler);
        if (shortcut != Keys.None)
        {
            item.ShortcutKeys = shortcut;
            item.ShowShortcutKeys = true;
        }

        return item;
    }

    private static ToolStripButton ToolButton(string text, EventHandler? handler) => new(text, null, handler);

    private void BuildToolbar()
    {
        _toolbar.Dock = DockStyle.Top;
        _toolbar.GripStyle = ToolStripGripStyle.Hidden;
        _toolbar.RenderMode = ToolStripRenderMode.System;
        _toolbar.Padding = new Padding(6, 3, 6, 3);

        _connectionBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _connectionBox.ToolTipText = "已保存的连接";

        _toolbar.Items.Add(new ToolStripLabel("连接:"));
        _toolbar.Items.Add(_connectionBox);
        _toolbar.Items.Add(_connectButton);
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(ToolButton("打开数据库…", (_, _) => OpenDatabaseFile()));
        _toolbar.Items.Add(ToolButton("连接服务器…", (_, _) => NewConnection()));
        _toolbar.Items.Add(ToolButton("编辑连接…", (_, _) => EditCurrentConnection()));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(_refreshButton);
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(ToolButton("数据", (_, _) => SelectTab("dataPage")));
        _toolbar.Items.Add(ToolButton("表结构", (_, _) => SelectTab("schemaPage")));
        _toolbar.Items.Add(ToolButton("SQL 查询", (_, _) => SelectTab("sqlPage")));
        _toolbar.Items.Add(ToolButton("历史", (_, _) => SelectTab("historyPage")));

        _connectButton.Click += async (_, _) => await ToggleConnectionAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
    }

    private void BuildMainLayout()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel1,
            SplitterWidth = 6,
            Panel1MinSize = 180,
        };
        ApplySplitterRatio(split, 0.22);

        var treeHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 30,
            Text = "  数据库对象",
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.PanelBack,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
        };

        _tree.Dock = DockStyle.Fill;
        _tree.BorderStyle = BorderStyle.None;
        _tree.HideSelection = false;
        _tree.ShowNodeToolTips = true;
        _tree.ItemHeight = 24;
        _tree.AfterSelect += OnTreeAfterSelect;
        _tree.NodeMouseDoubleClick += OnTreeDoubleClick;
        _tree.BeforeExpand += OnTreeBeforeExpand;

        split.Panel1.Controls.Add(_tree);
        split.Panel1.Controls.Add(treeHeader);

        _tabs.Dock = DockStyle.Fill;
        _tabs.Padding = new Point(14, 6);
        _tabs.TabPages.Add(BuildDataPage());
        _tabs.TabPages.Add(BuildSchemaPage());
        _tabs.TabPages.Add(BuildSqlPage());
        _tabs.TabPages.Add(BuildHistoryPage());
        split.Panel2.Controls.Add(_tabs);

        Controls.Add(split);
    }

    private void BuildStatusBar()
    {
        var strip = new StatusStrip { SizingGrip = true };
        strip.Items.Add(_connectionStatus);
        strip.Items.Add(_rowStatus);
        Controls.Add(strip);
    }

    private static void ApplySplitterRatio(SplitContainer split, double ratio)
    {
        split.Resize += (_, _) =>
        {
            var span = split.Orientation == Orientation.Vertical ? split.Width : split.Height;
            if (span < 120)
            {
                return;
            }

            var distance = (int)(span * ratio);
            var min = split.Panel1MinSize + 10;
            var max = span - split.Panel2MinSize - 10;
            if (max <= min)
            {
                return;
            }

            try
            {
                split.SplitterDistance = Math.Clamp(distance, min, max);
            }
            catch (InvalidOperationException)
            {
                // layout is mid-flight; the next resize will settle it
            }
        };
    }

    private void SelectTab(string name)
    {
        var page = _tabs.TabPages[name];
        if (page is not null)
        {
            _tabs.SelectedTab = page;
        }
    }
}

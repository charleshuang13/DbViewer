using System.Data.Common;
using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm : Form
{
    private static readonly int[] PageSizes = { 50, 100, 200, 500, 1000 };

    private readonly ConnectionStore _store = new();
    private readonly string? _initialFile;

    private DbConnection? _connection;
    private SchemaService? _schema;
    private DbProvider? _provider;
    private ConnectionInfo? _current;

    private TableDetails? _table;

    /// <summary>
    /// v4.42.5：网格里真正渲染的是哪张表。切表时 _table 会先换，数据加载失败就留在旧网格上，
    /// 编辑/删除会拿新表的主键列去操作旧表的行 —— 这一条用来拒绝这种操作。
    /// </summary>
    private TableDetails? _renderedTable;

    /// <summary>v4.42.5：只读保护（默认开）。</summary>
    private bool _readOnly = true;

    /// <summary>菜单里的「只读保护」勾选项。</summary>
    private ToolStripMenuItem? _readOnlyItem;
    private readonly List<Dictionary<string, object?>> _pageRows = new();
    private long _rowCount;
    private long _offset;
    private int _pageSize = 200;
    private string? _sortColumn;
    private bool _sortDescending;
    private string? _keyword;
    private string? _whereFilter;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _queryCts;
    private int _tableLoadToken;

    private readonly TreeView _tree = new();
    private readonly TabControl _tabs = new();
    private readonly MenuStrip _menu = new();
    private readonly ToolStrip _toolbar = new();
    private readonly ToolStripComboBox _connectionBox = new() { Width = 220 };
    private readonly ToolStripButton _connectButton = new("连接");
    private readonly ToolStripButton _refreshButton = new("刷新");
    private readonly ToolStripStatusLabel _connectionStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _rowStatus = new();

    private readonly DataGridView _grid = new();
    private readonly TextBox _searchBox = new() { Width = 180 };
    private readonly TextBox _filterBox = new() { Width = 240 };
    private readonly ComboBox _pageSizeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 72 };
    private readonly Label _totalLabel = new() { AutoSize = true, ForeColor = Ui.Muted };
    private readonly Label _pageInfoLabel = new() { AutoSize = true, ForeColor = Ui.Muted };
    private readonly Label _tableTitle = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5F, FontStyle.Bold) };
    private readonly Button _firstButton = Ui.Button("« 首页");
    private readonly Button _prevButton = Ui.Button("‹ 上一页");
    private readonly Button _nextButton = Ui.Button("下一页 ›");
    private readonly Button _lastButton = Ui.Button("末页 »");
    private readonly Button _addRowButton = Ui.Button("新增行");
    private readonly Button _editRowButton = Ui.Button("编辑行");
    private readonly Button _deleteRowButton = Ui.Button("删除行");
    private readonly Button _exportPageButton = Ui.Button("导出当前页…");
    private readonly Button _exportTableButton = Ui.Button("导出整表 CSV…");
    private readonly Button _searchButton = Ui.Button("搜索");
    private readonly Button _clearSearchButton = Ui.Button("清除搜索");
    private readonly Button _applyFilterButton = Ui.Button("应用过滤");

    private readonly DataGridView _columnsGrid = new();
    private readonly ListView _indexList = new() { View = View.Details, FullRowSelect = true };
    private readonly ListView _fkList = new() { View = View.Details, FullRowSelect = true };
    private readonly TextBox _ddlBox = new()
    {
        Multiline = true,
        ScrollBars = ScrollBars.Both,
        ReadOnly = true,
        Font = Ui.MonoFont,
        WordWrap = false,
        Dock = DockStyle.Fill,
    };
    private readonly Label _schemaTitle = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5F, FontStyle.Bold) };
    private readonly Label _schemaInfo = new() { AutoSize = true, ForeColor = Ui.Muted };
    private readonly Button _copyDdlButton = Ui.Button("复制 DDL");

    private readonly RichTextBox _sqlBox = new()
    {
        Dock = DockStyle.Fill,
        Font = Ui.MonoFont,
        AcceptsTab = true,
        HideSelection = false,
        WordWrap = false,
        ScrollBars = RichTextBoxScrollBars.Both,
        DetectUrls = false,
    };
    private readonly TabControl _resultTabs = new();
    private readonly Label _sqlStatus = new() { AutoSize = true, ForeColor = Ui.Muted };
    private readonly Button _runButton = Ui.Button("执行 (Ctrl+Enter)");
    private readonly Button _cancelButton = Ui.Button("取消");
    private readonly Button _exportResultButton = Ui.Button("导出结果…");
    private readonly Button _historyButton = Ui.Button("历史记录");
    private readonly Button _explainButton = Ui.Button("解释 SQL (Ctrl+Shift+E)");
    private readonly Button _sqlHelpButton = Ui.Button("语法帮助 (F1)");

    private readonly ListBox _historyList = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Button _loadHistoryButton = Ui.Button("载入编辑器");
    private readonly Button _runHistoryButton = Ui.Button("执行选中");
    private readonly Button _clearHistoryButton = Ui.Button("清空历史");

    public MainForm(string? initialFile = null)
    {
        Text = "DbViewer — 数据库查看器";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1280, 800);
        MinimumSize = new Size(980, 620);
        Font = new Font("Segoe UI", 9F);
        KeyPreview = true;
        _initialFile = initialFile;

        _store.Load();
        _pageSize = Math.Clamp(_store.Settings.PageSize, 10, 5000);
        _readOnly = _store.Settings.ReadOnly;

        BuildMainLayout();
        BuildStatusBar();
        BuildToolbar();
        BuildMenu();
        EnableDatabaseDrop();

        // Without hosting these two the menu bar and toolbar exist but never show.
        // Docking order: Fill container first, then the top bars — the last one added docks outermost.
        Controls.Add(_toolbar);
        Controls.Add(_menu);
        MainMenuStrip = _menu;

        LoadConnectionsIntoBox();
        LoadHistoryList();
        UpdateConnectionUi();

        Shown += async (_, _) => await StartAsync();
        FormClosing += (_, _) =>
        {
            _store.Settings.PageSize = _pageSize;
            try
            {
                _store.SaveSettings();
            }
            catch
            {
                // settings persistence is best effort
            }

            _loadCts?.Cancel();
            _queryCts?.Cancel();
            _warmCts?.Cancel();
            _completionPopup.Dispose();
            _connection?.Dispose();
        };
        KeyDown += OnMainKeyDown;

        // v4.42.5：记住用户拖出来的列宽（写 settings，关闭窗口时统一落盘）
        _grid.ColumnWidthChanged += (_, e) =>
        {
            if (_renderedTable is null || e.Column is null)
            {
                return;
            }

            var dict = _store.Settings.ColumnWidths;
            if (dict.Count > 5000)
            {
                dict.Clear();
            }

            dict[_renderedTable.Object.DisplayName + "\u0001" + e.Column.HeaderText] = e.Column.Width;
        };
    }

    private bool IsConnected => _connection is not null && _provider is not null;

    private void SetStatus(string text) => _connectionStatus.Text = text;

    private void SetRowStatus(string text) => _rowStatus.Text = text;

    private void SetBusy(bool busy)
    {
        UseWaitCursor = busy;
        _tree.Enabled = !busy;
    }

    private void UpdateConnectionUi()
    {
        var connected = IsConnected;
        _connectButton.Text = connected ? "断开" : "连接";
        _refreshButton.Enabled = connected;
        _searchBox.Enabled = connected && _table is not null;
        _filterBox.Enabled = connected && _table is not null;
        _addRowButton.Enabled = connected && _table?.IsEditable == true;
        _editRowButton.Enabled = connected && _table?.IsEditable == true;
        _deleteRowButton.Enabled = connected && _table?.IsEditable == true;
        _exportPageButton.Enabled = connected && _table is not null;
        _exportTableButton.Enabled = connected && _table is not null;
        _runButton.Enabled = connected;
        _cancelButton.Enabled = false;

        SetStatus(connected && _current is not null
            ? $"{_current.Name} ({_provider!.DisplayName}) 已连接"
            : "未连接数据库");
    }

    private void OnMainKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.Enter && _tabs.SelectedTab == _tabs.TabPages["sqlPage"])
        {
            e.SuppressKeyPress = true;
            RunSqlFromEditor();
            return;
        }

        if (e.KeyCode == Keys.F5 && _tabs.SelectedTab == _tabs.TabPages["sqlPage"])
        {
            e.SuppressKeyPress = true;
            RunSqlFromEditor();
            return;
        }

        if (e.KeyCode == Keys.F5 && _tabs.SelectedTab == _tabs.TabPages["dataPage"])
        {
            e.SuppressKeyPress = true;
            _ = LoadPageAsync(reset: false);
        }
    }
}

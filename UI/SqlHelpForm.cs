using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>Static SQL cheat sheet: syntax, completion behaviour, shortcuts and provider differences.</summary>
internal sealed class SqlHelpForm : Form
{
    private const string SyntaxHelp = """
-- 查询
SELECT 列, 表达式 AS 别名
FROM 表 [别名]
[JOIN 其他表 ON 连接条件]
[WHERE 过滤条件]
[GROUP BY 列]
[HAVING 分组过滤]
[ORDER BY 列 [ASC | DESC]]
[LIMIT 行数 [OFFSET 偏移]];

-- 聚合
SELECT 状态, COUNT(*) AS 数量, SUM(金额) AS 合计
FROM 订单
GROUP BY 状态
HAVING COUNT(*) > 1;

-- 公共表表达式（CTE）
WITH 最近订单 AS (
    SELECT * FROM 订单 WHERE 下单时间 >= '2024-01-01'
)
SELECT * FROM 最近订单;

-- 连接
SELECT c.name, o.total
FROM customers AS c
LEFT JOIN orders AS o ON o.customer_id = c.id
WHERE c.id > 10
ORDER BY o.total DESC;

-- 写入
INSERT INTO customers (id, name) VALUES (1, '张三');
UPDATE customers SET name = '李四' WHERE id = 1;
DELETE FROM customers WHERE id = 1;

-- 结构
CREATE TABLE demo (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
ALTER TABLE demo ADD COLUMN note TEXT;
DROP TABLE demo;

-- 事务
BEGIN;
UPDATE ...;
COMMIT;   -- 出错时 ROLLBACK;
""";

    private const string CompletionHelp = """
补全触发
  · 输入字母或 _ . $ # @ 等标识符字符后自动弹出候选
  · Ctrl+Space 手动打开补全
  · ↑ / ↓ 选择，PageUp / PageDown 翻页
  · Enter / Tab 插入候选，Esc 关闭
  · 鼠标单击候选即可插入

候选来源
  · 关键字和函数：按当前数据库类型过滤（例如 SQL Server 没有 LIMIT）
  · 表 / 视图：连接后自动读取的对象列表
  · 列：光标前有 "别名." 或 "表名." 时，例如 c. 或 orders.
  · 只显示与已输入前缀匹配的候选，前缀越完整越精确

编辑器快捷键
  Ctrl+Enter / F5   执行 SQL（有选区时只执行选区）
  Ctrl+Shift+E      解释当前语句（结构、过滤、风险提示、执行计划文本）
  Ctrl+Space        打开补全
  F1                打开本帮助
  Ctrl+O / Ctrl+N   打开 SQLite 文件 / 连接服务器

语句解释
  · 默认只做静态分析，不会执行任何 SQL
  · PostgreSQL 勾选 EXPLAIN ANALYZE 后，执行计划会在你的数据库里真实运行一次
  · 执行计划由 DbViewer 生成语句文本，复制后也可在你的数据库工具中运行
""";

    private readonly RichTextBox _syntaxBox = Editor();
    private readonly RichTextBox _completionBox = Editor();
    private readonly RichTextBox _providerBox = Editor();
    private readonly Label _status = new() { AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(8, 9, 2, 0) };
    private readonly Button _copyButton = Ui.Button("复制当前页");
    private readonly Button _closeButton = Ui.Button("关闭");

    public SqlHelpForm(DbProvider? provider)
    {
        Text = provider is null ? "SQL 语法与快捷键" : $"SQL 语法与快捷键 · {provider.DisplayName}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 620);
        MinimumSize = new Size(560, 420);
        MinimizeBox = false;
        ShowIcon = false;
        Font = new Font("Segoe UI", 9F);
        KeyPreview = true;

        _syntaxBox.Text = SyntaxHelp;
        _completionBox.Text = CompletionHelp;
        _providerBox.Text = ProviderHelp(provider);
        SelectToStart(_syntaxBox);
        SelectToStart(_completionBox);
        SelectToStart(_providerBox);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(Page("常用语法", _syntaxBox));
        tabs.TabPages.Add(Page("补全与快捷键", _completionBox));
        tabs.TabPages.Add(Page("数据库差异", _providerBox));

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
        };
        bar.Controls.Add(_copyButton);
        bar.Controls.Add(_status);
        bar.Controls.Add(_closeButton);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(8, 8, 8, 6),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(tabs, 0, 0);
        root.Controls.Add(bar, 0, 1);
        Controls.Add(root);

        _copyButton.Click += (_, _) => Copy(CurrentText(tabs));
        _closeButton.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                Close();
            }
        };

        AcceptButton = _closeButton;
        CancelButton = _closeButton;
    }

    private static RichTextBox Editor() => new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        Font = Ui.MonoFont,
        WordWrap = false,
        ScrollBars = RichTextBoxScrollBars.Both,
        DetectUrls = false,
        BackColor = Color.White,
        Text = string.Empty,
    };

    private static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(4) };
        page.Controls.Add(content);
        return page;
    }

    private static void SelectToStart(RichTextBox box)
    {
        box.SelectionStart = 0;
        box.SelectionLength = 0;
    }

    private static string CurrentText(TabControl tabs)
    {
        var page = tabs.SelectedTab;
        var box = page?.Controls.OfType<RichTextBox>().FirstOrDefault();
        return box?.Text ?? string.Empty;
    }

    private void Copy(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            _status.Text = "已复制到剪贴板";
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "复制失败");
        }
    }

    private static string ProviderHelp(DbProvider? provider)
    {
        var kind = provider?.Kind;
        var lines = new List<string>
        {
            "不同数据库的语法差异（补全会按当前连接过滤不支持的写法）",
            string.Empty,
            "SQLite",
            "  · 分页 LIMIT n OFFSET m；没有 TOP / FETCH FIRST",
            "  · 自增列 INTEGER PRIMARY KEY AUTOINCREMENT",
            "  · 字符串拼接 ||，日期以 TEXT / INTEGER 存储",
            "  · 执行计划 EXPLAIN QUERY PLAN（不执行语句）",
            string.Empty,
            "SQL Server",
            "  · 分页 ORDER BY ... OFFSET n ROWS FETCH NEXT m ROWS ONLY，或 TOP (n)",
            "  · 没有 LIMIT；标识符用 [方括号]",
            "  · 字符串拼接 +，取前 N 行用 SELECT TOP 10 ...",
            "  · 执行计划 SET SHOWPLAN_TEXT ON（脚本含 GO，需要手动运行）",
            string.Empty,
            "MySQL",
            "  · 分页 LIMIT n OFFSET m；标识符用 `反引号`",
            "  · 字符串拼接 CONCAT(...)，可 EXPLAIN FORMAT=JSON",
            string.Empty,
            "PostgreSQL",
            "  · 分页 LIMIT n OFFSET m；不区分大小写匹配可用 ILIKE",
            "  · 标识符用 \"双引号\"，字符串拼接 ||",
            "  · 执行计划 EXPLAIN (VERBOSE)，需要真实耗时可改 EXPLAIN ANALYZE（会执行语句）",
        };

        if (kind is not null)
        {
            lines.Add(string.Empty);
            lines.Add("当前连接：" + provider!.DisplayName);
        }

        return string.Join(Environment.NewLine, lines);
    }
}

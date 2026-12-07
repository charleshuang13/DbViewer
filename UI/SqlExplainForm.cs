using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>
/// Read only view of a <see cref="SqlExplanation"/> plus the provider specific plan statement.
/// Nothing in this dialog talks to the database: the plan is produced as text for the user to
/// review, copy or run manually in their own tool.
/// </summary>
internal sealed class SqlExplainForm : Form
{
    private readonly SqlExplanation _explanation;
    private readonly DbProvider _provider;
    private readonly string _sql;

    private readonly Label _summary = new() { AutoSize = true, Text = string.Empty };
    private readonly RichTextBox _explainBox = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        Font = Ui.MonoFont,
        WordWrap = false,
        ScrollBars = RichTextBoxScrollBars.Both,
        DetectUrls = false,
        BackColor = Color.White,
    };
    private readonly TextBox _planBox = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        Multiline = true,
        Font = Ui.MonoFont,
        WordWrap = false,
        ScrollBars = ScrollBars.Both,
        BackColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly Label _planNote = new() { AutoSize = true, ForeColor = Ui.Muted, MaximumSize = new Size(760, 0) };
    private readonly CheckBox _analyzeBox = new() { AutoSize = true, Text = "使用 EXPLAIN ANALYZE（PostgreSQL：会真正执行语句）" };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(8, 9, 2, 0) };
    private readonly Button _copyExplainButton = Ui.Button("复制解释");
    private readonly Button _copyPlanButton = Ui.Button("复制计划");
    private readonly Button _closeButton = Ui.Button("关闭");

    public SqlExplainForm(SqlExplanation explanation, DbProvider provider, string sql)
    {
        _explanation = explanation;
        _provider = provider;
        _sql = sql;

        Text = $"解释 SQL · {provider.DisplayName}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(880, 640);
        MinimumSize = new Size(640, 440);
        MinimizeBox = false;
        ShowIcon = false;
        Font = new Font("Segoe UI", 9F);
        KeyPreview = true;

        BuildLayout();
        FillExplanation();
        UpdatePlan();

        _copyExplainButton.Click += (_, _) => Copy(_explainBox.Text, "解释已复制");
        _copyPlanButton.Click += (_, _) => Copy(_planBox.Text, "计划语句已复制");
        _closeButton.Click += (_, _) => Close();
        _analyzeBox.CheckedChanged += (_, _) => UpdatePlan();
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

    private void BuildLayout()
    {
        SuspendLayout();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            Panel1MinSize = 120,
            Panel2MinSize = 120,
        };

        _summary.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
        _summary.Margin = new Padding(2, 2, 2, 8);
        _summary.MaximumSize = new Size(ClientSize.Width - 32, 0);
        var warningCount = _explanation.Warnings.Count;
        _summary.Text = _explanation.Summary + (warningCount > 0 ? $" · {warningCount} 条提示" : string.Empty);

        split.Panel1.Controls.Add(_explainBox);
        split.Panel1.Controls.Add(SectionHeader("语句解释"));
        split.Panel2.Controls.Add(BuildPlanPanel());

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
        };
        bar.Controls.Add(_copyExplainButton);
        bar.Controls.Add(_copyPlanButton);
        bar.Controls.Add(_status);
        bar.Controls.Add(_closeButton);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(8, 8, 8, 6),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_summary, 0, 0);
        root.Controls.Add(split, 0, 1);
        root.Controls.Add(bar, 0, 2);
        Controls.Add(root);

        Shown += (_, _) =>
        {
            var span = split.Height;
            var distance = (int)(span * 0.56);
            if (span > 280 && distance > split.Panel1MinSize && distance < span - split.Panel2MinSize)
            {
                split.SplitterDistance = distance;
            }
        };

        ResumeLayout(true);
    }

    private Control BuildPlanPanel()
    {
        _planNote.Text = SqlExplainer.DescribePlanSupport(_provider, analyze: false) +
                         Environment.NewLine +
                         "计划语句只是文本：复制后在对应的数据库工具中运行，DbViewer 不会自动执行它。";
        // Only PostgreSQL can run EXPLAIN ANALYZE here; hiding the switch beats a greyed out checkbox.
        _analyzeBox.Visible = _provider.Kind == DbProviderKind.PostgreSql;
        _analyzeBox.Checked = false;
        _analyzeBox.Margin = new Padding(6, 2, 2, 4);

        var inner = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
        };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _planNote.Margin = new Padding(6, 2, 6, 4);
        inner.Controls.Add(SectionHeader("执行计划语句（仅生成文本）"), 0, 0);
        inner.Controls.Add(_planNote, 0, 1);
        inner.Controls.Add(_analyzeBox, 0, 2);
        inner.Controls.Add(_planBox, 0, 3);
        return inner;
    }

    private static Label SectionHeader(string text) => new()
    {
        Dock = DockStyle.Top,
        AutoSize = false,
        Height = 24,
        Text = "  " + text,
        TextAlign = ContentAlignment.MiddleLeft,
        BackColor = Ui.PanelBack,
        Font = new Font("Segoe UI", 9F, FontStyle.Bold),
        Margin = new Padding(0),
    };

    private void FillExplanation()
    {
        _explainBox.Clear();

        // The summary already sits in the header label, so the first line (plus the blank after it) is dropped.
        var lines = _explanation.ToPlainText().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var start = 0;
        if (lines.Count > 0 && string.Equals(lines[0], _explanation.Summary, StringComparison.Ordinal))
        {
            start = 1;
            while (start < lines.Count && lines[start].Length == 0)
            {
                start++;
            }
        }

        foreach (var line in lines.Skip(start))
        {
            var lineStart = _explainBox.TextLength;
            _explainBox.AppendText(line + Environment.NewLine);
            if (line.StartsWith("语句 ", StringComparison.Ordinal))
            {
                _explainBox.Select(lineStart, line.Length);
                _explainBox.SelectionColor = Ui.Accent;
                _explainBox.SelectionFont = new Font(Ui.MonoFont, FontStyle.Bold);
            }
            else if (line.Contains('⚠'))
            {
                _explainBox.Select(lineStart, line.Length);
                _explainBox.SelectionColor = Color.Firebrick;
            }

            _explainBox.Select(_explainBox.TextLength, 0);
            _explainBox.SelectionColor = SystemColors.ControlText;
            _explainBox.SelectionFont = Ui.MonoFont;
        }

        _explainBox.SelectionStart = 0;
        _explainBox.SelectionLength = 0;
    }

    private void UpdatePlan()
    {
        _planBox.Text = SqlExplainer.BuildPlanSql(_sql, _provider, _analyzeBox.Checked);
        _planNote.Text = SqlExplainer.DescribePlanSupport(_provider, _analyzeBox.Checked) +
                         Environment.NewLine +
                         "计划语句只是文本：复制后在对应的数据库工具中运行，DbViewer 不会自动执行它。";
    }

    private void Copy(string text, string message)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            _status.Text = message;
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "复制失败");
        }
    }
}

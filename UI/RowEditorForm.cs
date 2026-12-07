using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>Insert / edit a single row with per-column type conversion and NULL handling.</summary>
public sealed class RowEditorForm : Form
{
    private sealed record Field(ColumnInfo Column, TextBox Box, CheckBox Omit, string Initial);

    private readonly DbProvider _provider;
    private readonly TableDetails _details;
    private readonly bool _isInsert;
    private readonly IReadOnlyDictionary<string, object?> _row;
    private readonly List<Field> _fields = new();
    private readonly ToolTip _tips = new();
    private readonly Label _message = new() { AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(4, 8, 4, 0) };

    public RowEditorForm(DbProvider provider, TableDetails details, bool isInsert, IReadOnlyDictionary<string, object?>? row = null)
    {
        _provider = provider;
        _details = details;
        _isInsert = isInsert;
        _row = row ?? new Dictionary<string, object?>();

        Text = (isInsert ? "新增行 - " : "编辑行 - ") + details.Object.DisplayName;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(760, 560);
        MinimumSize = new Size(560, 360);
        Font = new Font("Segoe UI", 9F);

        BuildLayout();
    }

    public IReadOnlyDictionary<string, object?> Values { get; private set; } = new Dictionary<string, object?>();

    private void BuildLayout()
    {
        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 40,
            Padding = new Padding(14, 12, 14, 0),
            ForeColor = Ui.Muted,
            Text = _isInsert
                ? "勾选右侧复选框表示该列使用数据库默认值 / 不参与插入。"
                : "勾选右侧复选框表示写入 NULL；主键列不可修改。",
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 4, 12, 4),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));

        var columns = _details.Columns.OrderBy(c => c.Ordinal).ToList();
        var rowIndex = 0;
        foreach (var column in columns)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var label = new Label
            {
                Text = column.Name,
                AutoSize = false,
                Dock = DockStyle.Fill,
                Height = 24,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font = new Font("Segoe UI", 9F, column.IsPrimaryKey ? FontStyle.Bold : FontStyle.Regular),
            };
            _tips.SetToolTip(label, $"{column.Name} · {column.TypeSummary}");

            var existing = _row.TryGetValue(column.Name, out var current) ? current : null;
            var text = existing switch
            {
                null => string.Empty,
                byte[] bytes => "0x" + Convert.ToHexString(bytes),
                _ => Ui.Format(existing),
            };

            var box = new TextBox
            {
                Text = text,
                Dock = DockStyle.Fill,
                ReadOnly = !_isInsert && column.IsPrimaryKey,
            };

            var omitAllowed = _isInsert
                ? column.IsNullable || !string.IsNullOrWhiteSpace(column.DefaultValue) ||
                  (column.IsPrimaryKey && ValueConverter.IsInteger(column.DataType.ToLowerInvariant()))
                : column.IsNullable && !column.IsPrimaryKey;

            var omit = new CheckBox
            {
                Text = _isInsert ? "默认/NULL" : "NULL",
                AutoSize = true,
                Enabled = omitAllowed,
                Checked = omitAllowed && existing is null,
                Margin = new Padding(6, 5, 4, 0),
            };

            box.TextChanged += (_, _) =>
            {
                if (box.Text.Length > 0)
                {
                    omit.Checked = false;
                }
            };

            _fields.Add(new Field(column, box, omit, box.Text));
            table.Controls.Add(label, 0, rowIndex);
            table.Controls.Add(box, 1, rowIndex);
            table.Controls.Add(omit, 2, rowIndex);
            rowIndex++;
        }

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(table);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 44,
            Padding = new Padding(8),
            WrapContents = false,
        };
        var ok = Ui.Button("确定", (_, _) => Accept());
        var cancel = Ui.Button("取消", (_, _) => DialogResult = DialogResult.Cancel);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(14, 0, 14, 0) };
        bottom.Controls.Add(_message);

        Controls.Add(scroll);
        Controls.Add(bottom);
        Controls.Add(buttons);
        Controls.Add(header);

        AcceptButton = ok;
        CancelButton = cancel;
    }

    private void Accept()
    {
        var values = new Dictionary<string, object?>();
        _message.Text = string.Empty;

        foreach (var field in _fields)
        {
            var column = field.Column;

            if (_isInsert && field.Omit.Checked)
            {
                if (!column.IsNullable && string.IsNullOrWhiteSpace(column.DefaultValue) &&
                    !(column.IsPrimaryKey && ValueConverter.IsInteger(column.DataType.ToLowerInvariant())))
                {
                    Fail($"{column.Name} 是必填列，不能使用默认值。", field);
                    return;
                }

                continue;
            }

            // v4.42.5：计算列 / 生成列 / rowversion 不能出现在 INSERT/UPDATE 的列清单里
            if (column.IsComputed)
            {
                continue;
            }

            if (!_isInsert && (column.IsPrimaryKey || field.Omit.Checked))
            {
                if (!column.IsPrimaryKey)
                {
                    values[column.Name] = null;
                }

                continue;
            }

            // v4.42.5：只提交真正改过的列。以前整行回写 —— 两个人同时编辑同一行时，
            // 后保存的会把别人刚改的列覆盖回旧值，而且 affected=1，没有任何提示。
            if (!_isInsert && field.Initial == field.Box.Text)
            {
                continue;
            }

            if (!ValueConverter.TryParse(field.Box.Text, column.DataType, out var value, out var error))
            {
                Fail($"{column.Name}: {error}", field);
                return;
            }

            values[column.Name] = value;
        }

        if (values.Count == 0)
        {
            _message.Text = "没有需要写入的列。";
            return;
        }

        Values = values;
        DialogResult = DialogResult.OK;
    }

    private void Fail(string message, Field? field)
    {
        _message.Text = message;
        if (field is not null)
        {
            field.Box.Focus();
        }
    }
}

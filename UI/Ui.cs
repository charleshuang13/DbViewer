using System.Globalization;
using System.Reflection;
using System.Text;

namespace DbViewer.UI;

internal static class Ui
{
    public static readonly Font MonoFont = new("Consolas", 10F);
    public static readonly Color Accent = Color.FromArgb(0, 120, 212);
    public static readonly Color Muted = Color.FromArgb(96, 96, 96);
    public static readonly Color PanelBack = Color.FromArgb(246, 247, 249);

    /// <summary>v4.42.5：网格里 NULL 的显示文本 —— 以前和空字符串长得一模一样，无法区分。</summary>
    public const string NullText = "NULL";

    /// <summary>NULL 单元格用的灰色斜体。</summary>
    public static readonly Font NullFont = new("Segoe UI", 9F, FontStyle.Italic);

    public static string Format(object? value) => value switch
    {
        null => string.Empty,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    public static string Preview(object? value, int max = 240)
    {
        var text = value switch
        {
            byte[] bytes => "0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 32)) + (bytes.Length > 32 ? "…" : string.Empty),
            string s => s.Replace("\r", " ").Replace("\n", " "),
            _ => Format(value),
        };

        return text.Length <= max ? text : text[..max] + "…";
    }

    public static DataGridViewTextBoxColumn Column(string name, string header, int width = 150)
    {
        return new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            Width = width,
            SortMode = DataGridViewColumnSortMode.Programmatic,
            ReadOnly = true,
        };
    }

    public static void Style(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToOrderColumns = true;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        grid.BackgroundColor = SystemColors.Window;
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 28;
        grid.RowTemplate.Height = 24;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(244, 245, 247);
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 250, 252);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 228, 247);
        grid.DefaultCellStyle.SelectionForeColor = Color.Black;

        var property = typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
        property?.SetValue(grid, true);
    }

    public static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Muted,
        Margin = new Padding(6, 9, 2, 0),
    };

    public static Button Button(string text, EventHandler? onClick = null)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(3, 3, 3, 3),
            UseVisualStyleBackColor = true,
        };

        if (onClick is not null)
        {
            button.Click += onClick;
        }

        return button;
    }

    public static bool SuppressDialogs { get; set; }

    public static void ShowError(IWin32Window? owner, string message, string title = "出错了")
    {
        if (SuppressDialogs)
        {
            Console.Error.WriteLine($"[{title}] {message}");
            return;
        }

        MessageBox.Show(owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    public static void ShowInfo(IWin32Window? owner, string message, string title = "DbViewer")
    {
        if (SuppressDialogs)
        {
            Console.Out.WriteLine($"[{title}] {message}");
            return;
        }

        MessageBox.Show(owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public static string Describe(Exception ex) =>
        ex is AggregateException aggregate
            ? string.Join(Environment.NewLine, aggregate.Flatten().InnerExceptions.Select(e => Describe(e)))
            : ex.Message + (ex.InnerException is null ? string.Empty : Environment.NewLine + ex.InnerException.Message);

    public static string JoinLines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

    public static string SqlPreview(string? sql, int max = 200)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(sql.Replace("\r", " ").Replace("\n", " ").Trim());
        while (builder.ToString().Contains("  ", StringComparison.Ordinal))
        {
            builder.Replace("  ", " ");
        }

        var text = builder.ToString();
        return text.Length <= max ? text : text[..max] + "…";
    }
}

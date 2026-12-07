using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>
/// Non activating, owner drawn candidate list for the SQL editor. The editor keeps the keyboard
/// focus, so arrow/enter/escape handling lives there and is forwarded to <see cref="MoveSelection"/>
/// and <see cref="Accept"/>; the mouse can also pick an item directly. Stay-on-top is requested via
/// WS_EX_TOPMOST in <see cref="CreateParams"/> on purpose: setting <see cref="Form.TopMost"/> makes
/// WinForms show the form with SW_SHOW and it would steal the focus from the editor.
/// </summary>
internal sealed class SqlCompletionPopup : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int RowHeight = 22;
    private const int MaxRows = 12;

    private static readonly Font RowFont = new("Segoe UI", 9F);
    private static readonly Font BadgeFont = new("Segoe UI", 8.25F);
    private static readonly Color SelectionBack = Color.FromArgb(204, 228, 247);

    private readonly NoFocusListBox _list;

    public SqlCompletionPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        ControlBox = false;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(186, 194, 204);
        Padding = new Padding(1);

        _list = new NoFocusListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = RowHeight,
            IntegralHeight = false,
            Font = RowFont,
            BackColor = Color.White,
            ForeColor = SystemColors.ControlText,
            TabStop = false,
            SelectionMode = SelectionMode.One,
        };
        _list.DrawItem += OnDrawItem;
        _list.MouseMove += OnMouseMove;
        _list.MouseDown += OnMouseDown;
        Controls.Add(_list);
    }

    public event EventHandler<SqlCompletionItem>? ItemChosen;

    public SqlCompletionItem? SelectedItem => _list.SelectedItem as SqlCompletionItem;

    public int Count => _list.Items.Count;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExNoActivate | WsExToolWindow | WsExTopMost;
            return parameters;
        }
    }

    /// <summary>Fills the popup and places it at <paramref name="anchor"/> (screen pixels, below the caret).</summary>
    public void ShowItems(IReadOnlyList<SqlCompletionItem> items, Point anchor)
    {
        var width = 320;
        foreach (var item in items)
        {
            var measured = TextRenderer.MeasureText(item.Display, RowFont).Width
                           + TextRenderer.MeasureText(item.Detail, BadgeFont).Width
                           + 96;
            width = Math.Max(width, measured);
        }

        width = Math.Clamp(width, 280, 560);
        var rows = Math.Clamp(items.Count, 1, MaxRows);
        var height = (rows * RowHeight) + 4;

        var area = Screen.FromPoint(anchor).WorkingArea;
        if (anchor.X + width > area.Right)
        {
            anchor.X = Math.Max(area.Left, area.Right - width);
        }

        var top = anchor.Y;
        if (top + height > area.Bottom)
        {
            top = Math.Max(area.Top, anchor.Y - height - RowHeight - 8);
        }

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in items)
        {
            _list.Items.Add(item);
        }

        _list.EndUpdate();
        _list.SelectedIndex = items.Count > 0 ? 0 : -1;

        Bounds = new Rectangle(anchor.X, top, width, height);
        if (Visible)
        {
            Invalidate(true);
        }
        else
        {
            Show();
        }
    }

    /// <summary>Moves the highlight by <paramref name="delta"/> rows (clamped, no wrap around).</summary>
    public void MoveSelection(int delta)
    {
        if (_list.Items.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(_list.SelectedIndex + delta, 0, _list.Items.Count - 1);
        if (index != _list.SelectedIndex)
        {
            _list.SelectedIndex = index;
        }
    }

    /// <summary>Raises <see cref="ItemChosen"/> for the highlighted row.</summary>
    public void Accept()
    {
        if (SelectedItem is { } item)
        {
            ItemChosen?.Invoke(this, item);
        }
    }

    public void HidePopup()
    {
        if (Visible)
        {
            Hide();
        }
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        var index = _list.IndexFromPoint(e.Location);
        if (index >= 0 && index != _list.SelectedIndex)
        {
            _list.SelectedIndex = index;
        }
    }

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        var index = _list.IndexFromPoint(e.Location);
        if (index < 0)
        {
            return;
        }

        _list.SelectedIndex = index;
        Accept();
    }

    private void OnDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count)
        {
            return;
        }

        var item = (SqlCompletionItem)_list.Items[e.Index];
        var selected = e.Index == _list.SelectedIndex;
        using (var back = new SolidBrush(selected ? SelectionBack : Color.White))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }

        var bounds = e.Bounds;
        const int padding = 6;

        var badge = KindLabel(item.Kind);
        var badgeWidth = TextRenderer.MeasureText(badge, BadgeFont).Width + 12;
        var badgeRect = new Rectangle(bounds.X + padding, bounds.Y, badgeWidth, bounds.Height);
        TextRenderer.DrawText(e.Graphics, badge, BadgeFont, badgeRect, KindColor(item.Kind),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);

        var displayRect = new Rectangle(badgeRect.Right + 4, bounds.Y, Math.Max(20, bounds.Width - badgeWidth - 48), bounds.Height);
        TextRenderer.DrawText(e.Graphics, item.Display, RowFont, displayRect, SystemColors.ControlText,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        if (item.Detail.Length > 0 && item.Detail != badge)
        {
            var detailWidth = TextRenderer.MeasureText(item.Detail, BadgeFont).Width + 10;
            var detailRect = new Rectangle(bounds.Right - detailWidth - padding, bounds.Y, detailWidth, bounds.Height);
            if (detailRect.X > displayRect.Right)
            {
                TextRenderer.DrawText(e.Graphics, item.Detail, BadgeFont, detailRect, Ui.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }

    private static string KindLabel(SqlCompletionKind kind) => kind switch
    {
        SqlCompletionKind.Table => "表",
        SqlCompletionKind.View => "视图",
        SqlCompletionKind.Column => "列",
        SqlCompletionKind.Function => "函数",
        _ => "关键字",
    };

    private static Color KindColor(SqlCompletionKind kind) => kind switch
    {
        SqlCompletionKind.Table => Color.FromArgb(22, 110, 60),
        SqlCompletionKind.View => Color.FromArgb(16, 110, 120),
        SqlCompletionKind.Column => Color.FromArgb(112, 62, 150),
        SqlCompletionKind.Function => Color.FromArgb(168, 88, 10),
        _ => Color.FromArgb(24, 74, 160),
    };
}

/// <summary>
/// A list box that can never take the focus. Showing the popup used to hand focus to its first
/// selectable control, which made the editor raise Leave and close the popup it had just opened.
/// Rows are still selected programmatically and with the mouse; only keyboard focus is refused.
/// </summary>
internal sealed class NoFocusListBox : ListBox
{
    public NoFocusListBox()
    {
        SetStyle(ControlStyles.Selectable, false);
    }
}

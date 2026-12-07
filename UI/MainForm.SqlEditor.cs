using System.Data.Common;
using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>
/// SQL editor assistance: type-to-complete popup, statement explanation and the syntax help dialog.
/// The heavy lifting lives in <see cref="SqlCompletion"/> / <see cref="SqlExplainer"/>; this partial
/// only deals with WinForms plumbing, the schema cache and keyboard routing.
/// </summary>
public sealed partial class MainForm
{
    private readonly SqlCompletionPopup _completionPopup = new();
    private readonly Dictionary<string, IReadOnlyList<ColumnInfo>> _sqlColumnCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<DbObjectInfo> _sqlObjects = Array.Empty<DbObjectInfo>();
    private SqlCompletionResult? _completion;
    private int _completionCaret;
    private bool _applyingCompletion;
    private CancellationTokenSource? _warmCts;

    private bool IsSqlPageOpen => _tabs.SelectedTab == _tabs.TabPages["sqlPage"];

    private void WireSqlEditor()
    {
        _sqlBox.KeyDown += OnSqlEditorKeyDown;
        _sqlBox.KeyPress += OnSqlEditorKeyPress;
        _sqlBox.MouseDown += (_, _) => HideSqlCompletion();
        _sqlBox.MouseWheel += (_, _) => HideSqlCompletion();
        _sqlBox.VScroll += (_, _) => HideSqlCompletion();
        _sqlBox.HScroll += (_, _) => HideSqlCompletion();
        _sqlBox.Leave += (_, _) => HideSqlCompletion();
        _sqlBox.SelectionChanged += (_, _) =>
        {
            if (!_applyingCompletion && _completion is not null && _sqlBox.SelectionStart != _completionCaret)
            {
                HideSqlCompletion();
            }
        };

        _completionPopup.ItemChosen += (_, item) => AcceptSqlCompletion(item);
        _tabs.SelectedIndexChanged += (_, _) => HideSqlCompletion();
    }

    private void OnSqlEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_completion is not null)
        {
            switch (e.KeyCode)
            {
                case Keys.Down:
                    _completionPopup.MoveSelection(1);
                    Suppress(e);
                    return;
                case Keys.Up:
                    _completionPopup.MoveSelection(-1);
                    Suppress(e);
                    return;
                case Keys.PageDown:
                    _completionPopup.MoveSelection(8);
                    Suppress(e);
                    return;
                case Keys.PageUp:
                    _completionPopup.MoveSelection(-8);
                    Suppress(e);
                    return;
                case Keys.Enter:
                case Keys.Tab:
                    _completionPopup.Accept();
                    Suppress(e);
                    return;
                case Keys.Escape:
                    HideSqlCompletion();
                    Suppress(e);
                    return;
                case Keys.Left:
                case Keys.Right:
                case Keys.Home:
                case Keys.End:
                    HideSqlCompletion();
                    break;
            }
        }

        // Defensive: a popup whose candidate list went stale must still close on Esc.
        if (e.KeyCode == Keys.Escape && _completionPopup.Visible)
        {
            HideSqlCompletion();
            Suppress(e);
            return;
        }

        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.Space)
        {
            Suppress(e);
            ShowSqlCompletion(explicitRequest: true);
            return;
        }

        if (e.Control && e.Shift && !e.Alt && e.KeyCode == Keys.E)
        {
            Suppress(e);
            ShowSqlExplanation();
            return;
        }

        if (e.KeyCode == Keys.F1 && e.Modifiers == Keys.None)
        {
            Suppress(e);
            ShowSqlHelp();
        }
    }

    private static void Suppress(KeyEventArgs e)
    {
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    private void OnSqlEditorKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (!char.IsLetter(e.KeyChar) && e.KeyChar is not ('_' or '.' or '$' or '#' or '@'))
        {
            return;
        }

        // KeyPress runs before the character lands in the box: wait for the text/caret update.
        BeginInvoke(new Action(() => ShowSqlCompletion(explicitRequest: false)));
    }

    private void ShowSqlCompletion(bool explicitRequest)
    {
        if (!IsSqlPageOpen)
        {
            return;
        }

        if (!_sqlBox.Focused)
        {
            if (!explicitRequest)
            {
                return;
            }

            // Ctrl+Space from the menu/toolbar: move focus back so the popup anchors to the caret.
            _sqlBox.Focus();
        }

        var sql = _sqlBox.Text ?? string.Empty;
        var caret = Math.Clamp(_sqlBox.SelectionStart, 0, sql.Length);
        var result = SqlCompletion.Complete(new SqlCompletionRequest
        {
            Sql = sql,
            Caret = caret,
            Provider = _provider,
            Objects = _sqlObjects,
            ColumnLookup = LookupSqlColumns,
            DefaultTable = _table?.Object.Name,
        });

        if (!result.HasItems)
        {
            HideSqlCompletion();
            return;
        }

        // Typing a letter always has a prefix; "." and Ctrl+Space may legitimately start empty.
        if (!explicitRequest && result.Prefix.Length == 0 && result.Context != SqlCompletionContext.QualifiedColumn)
        {
            HideSqlCompletion();
            return;
        }

        _completion = result;
        _completionCaret = caret;

        var position = _sqlBox.GetPositionFromCharIndex(caret);
        var anchor = _sqlBox.PointToScreen(new Point(position.X, position.Y + _sqlBox.Font.Height + 2));
        _completionPopup.ShowItems(result.Items, anchor);

        var status = $"{result.Items.Count} 个候选 · {ContextLabel(result.Context)}";
        if (result.Prefix.Length > 0)
        {
            status += $" · 前缀 “{result.Prefix}”";
        }

        SetRowStatus(status);
    }

    private void AcceptSqlCompletion(SqlCompletionItem item)
    {
        if (_completion is not { } completion)
        {
            HideSqlCompletion();
            return;
        }

        _applyingCompletion = true;
        try
        {
            var text = _sqlBox.Text ?? string.Empty;
            var start = Math.Clamp(completion.ReplaceStart, 0, text.Length);
            var length = Math.Clamp(completion.ReplaceLength, 0, text.Length - start);
            var insert = string.IsNullOrEmpty(item.InsertText) ? item.Name : item.InsertText;

            _sqlBox.Select(start, length);
            _sqlBox.SelectedText = insert;

            var caret = start + insert.Length - Math.Clamp(item.CaretOffset, 0, insert.Length);
            _sqlBox.SelectionStart = Math.Clamp(caret, 0, _sqlBox.TextLength);
            _sqlBox.SelectionLength = 0;
        }
        finally
        {
            _applyingCompletion = false;
        }

        HideSqlCompletion();
        _sqlBox.Focus();
        SetRowStatus("已插入 “" + item.Display + "”");
    }

    private void HideSqlCompletion()
    {
        _completion = null;
        _completionPopup.HidePopup();
    }

    private static string ContextLabel(SqlCompletionContext context) => context switch
    {
        SqlCompletionContext.StatementStart => "语句开始",
        SqlCompletionContext.TableName => "表 / 视图",
        SqlCompletionContext.QualifiedColumn => "列",
        SqlCompletionContext.Expression => "表达式",
        _ => "关键字",
    };

    private void ShowSqlExplanation()
    {
        if (_provider is null)
        {
            Ui.ShowInfo(this, "请先连接数据库，再解释 SQL。");
            return;
        }

        var sql = SqlAtCaret();
        if (string.IsNullOrWhiteSpace(sql))
        {
            Ui.ShowInfo(this, "请先在编辑器中输入 SQL。");
            return;
        }

        HideSqlCompletion();
        try
        {
            var explanation = SqlExplainer.Explain(sql, _provider);
            if (explanation.IsEmpty)
            {
                Ui.ShowInfo(this, "没有识别到可解释的语句。", "解释 SQL");
                return;
            }

            using var dialog = new SqlExplainForm(explanation, _provider, sql);
            dialog.ShowDialog(this);
            SetRowStatus($"已解释 {explanation.Statements.Count} 条语句 · {explanation.Warnings.Count} 条提示");
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "解释 SQL 失败");
        }
    }

    /// <summary>
    /// The selection when the user made one, otherwise just the statement the caret sits in, so a
    /// multi statement editor explains one statement instead of the whole script.
    /// </summary>
    private string SqlAtCaret()
    {
        var selected = _sqlBox.SelectedText;
        if (!string.IsNullOrWhiteSpace(selected))
        {
            return selected;
        }

        var text = _sqlBox.Text ?? string.Empty;
        var caret = Math.Clamp(_sqlBox.SelectionStart, 0, text.Length);
        var (start, end) = SqlTokenizer.StatementBounds(text, caret);
        if (start >= end && caret > 0)
        {
            // caret right after a ';' belongs to the statement before it
            (start, end) = SqlTokenizer.StatementBounds(text, caret - 1);
        }

        var statement = (start < end ? text[start..end] : text).Trim();
        return statement.Length > 0 ? statement : text;
    }

    private void ShowSqlHelp()
    {
        HideSqlCompletion();
        using var dialog = new SqlHelpForm(_provider);
        dialog.ShowDialog(this);
    }

    /// <summary>Column lookup handed to the completion engine; only ever reads the cache (never blocks the UI).</summary>
    private IReadOnlyList<ColumnInfo>? LookupSqlColumns(string table)
    {
        if (string.IsNullOrWhiteSpace(table))
        {
            return null;
        }

        var name = NormalizeSqlName(table);
        if (_sqlColumnCache.TryGetValue(name, out var columns))
        {
            return columns;
        }

        var dot = name.LastIndexOf('.');
        if (dot >= 0 && _sqlColumnCache.TryGetValue(name[(dot + 1)..], out columns))
        {
            return columns;
        }

        return null;
    }

    private void CacheSqlColumns(DbObjectInfo obj, IReadOnlyList<ColumnInfo> columns)
    {
        if (columns.Count == 0)
        {
            return;
        }

        _sqlColumnCache[obj.Name] = columns;
        if (!string.IsNullOrEmpty(obj.Schema))
        {
            _sqlColumnCache[obj.DisplayName] = columns;
        }
    }

    /// <summary>Strips provider quoting so "dbo.[customers]" and `customers` both hit the cache.</summary>
    private static string NormalizeSqlName(string name)
    {
        var cleaned = name.Trim().Trim('"', '[', ']', '`');
        return cleaned.Replace("\"\"", "\"").Replace("]]", "]").Replace("``", "`");
    }

    /// <summary>
    /// Reads column metadata for the object list on a private connection so completion can offer
    /// "alias." columns without ever touching the connection the user is querying with.
    /// </summary>
    private async Task WarmSqlColumnCacheAsync()
    {
        if (_provider is null || _current is null)
        {
            return;
        }

        var targets = _sqlObjects.Where(o => !_sqlColumnCache.ContainsKey(o.Name)).Take(60).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        _warmCts?.Cancel();
        var cts = new CancellationTokenSource();
        _warmCts = cts;

        DbConnection? connection = null;
        try
        {
            connection = _provider.CreateConnection(_current.ConnectionString);
            await connection.OpenAsync(cts.Token);
            var schema = new SchemaService(_provider);
            var loaded = 0;
            foreach (var obj in targets)
            {
                if (cts.IsCancellationRequested || loaded >= 40)
                {
                    break;
                }

                try
                {
                    var details = await schema.GetTableDetailsAsync(connection, obj);
                    if (cts.IsCancellationRequested)
                    {
                        break;
                    }

                    CacheSqlColumns(obj, details.Columns);
                    loaded++;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // metadata is best effort: a locked table must not break completion
                }
            }
        }
        catch
        {
            // completion still works with keywords and tables when the cache cannot be warmed
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }
}

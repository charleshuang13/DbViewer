using System.Globalization;
using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm
{
    private async Task RefreshAsync()
    {
        await LoadTreeAsync();
        if (_table is not null)
        {
            await LoadPageAsync(reset: false);
        }
    }

    private async Task GoToPageAsync(long offset)
    {
        _offset = Math.Max(0, offset);
        await LoadPageAsync(reset: false);
    }

    private async Task ApplySearchAsync()
    {
        _keyword = string.IsNullOrWhiteSpace(_searchBox.Text) ? null : _searchBox.Text.Trim();
        await LoadPageAsync(reset: true);
    }

    private async Task ApplyFilterAsync()
    {
        _whereFilter = string.IsNullOrWhiteSpace(_filterBox.Text) ? null : _filterBox.Text.Trim();
        await LoadPageAsync(reset: true);
    }

    private async Task LoadPageAsync(bool reset)
    {
        if (_schema is null || _connection is null || _provider is null || _table is null)
        {
            return;
        }

        var table = _table;
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        if (reset)
        {
            _offset = 0;
        }

        SetBusy(true);
        try
        {
            var countSql = DataBrowser.BuildCountSql(_provider, table, _whereFilter, _keyword);
            _rowCount = await CountAsync(countSql, cts.Token);

            var lastPageStart = _rowCount == 0 ? 0 : ((_rowCount - 1) / _pageSize) * _pageSize;
            if (_offset > lastPageStart)
            {
                _offset = lastPageStart;
            }

            var pageSql = DataBrowser.BuildPageSql(
                _provider, table, _whereFilter, _keyword, _sortColumn, _sortDescending, _offset, _pageSize);
            var result = await QueryService.ExecuteAsync(_connection, pageSql, _pageSize, cts.Token);

            if (cts.IsCancellationRequested || !ReferenceEquals(_table, table))
            {
                return;
            }

            RenderRows(result.ResultSets.FirstOrDefault(), table);
            UpdatePagingUi();
        }
        catch (OperationCanceledException)
        {
            // a newer load superseded this one
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                // v4.42.5：失败时不能把上一张表的数据留在网格里，否则用户以为在看新表，
                // 编辑/删除会打错表（用新表的主键去改旧表的行）。
                _renderedTable = null;
                _rowCount = -1;
                _grid.SuspendLayout();
                _grid.Rows.Clear();
                _grid.Columns.Clear();
                _pageRows.Clear();
                _grid.ResumeLayout();
                _pageInfoLabel.Text = "加载失败";
                _totalLabel.Text = "共 — 行";
                Ui.ShowError(this, Ui.Describe(ex), "加载数据失败");
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                SetBusy(false);
            }
        }
    }

    private async Task<long> CountAsync(string sql, CancellationToken ct)
    {
        using var cmd = SchemaService.CreateCommand(_connection!, sql);
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private void RenderRows(QueryResultSet? set, TableDetails table)
    {
        _grid.SuspendLayout();
        _grid.Columns.Clear();
        _grid.Rows.Clear();
        _pageRows.Clear();

        if (set is not null)
        {
            var tableKey = table.Object.DisplayName;
            for (var ci = 0; ci < set.Columns.Count; ci++)
            {
                var header = set.Columns[ci];
                var columnInfo = table.Columns.FirstOrDefault(c => string.Equals(c.Name, header, StringComparison.OrdinalIgnoreCase));
                // v4.42.5：Name 必须唯一（列名重复会直接抛「已添加具有相同名称的列」）；
                // 宽度优先用用户上次拖出来的值，不然每次刷新都复位。
                var savedKey = tableKey + "\u0001" + header;
                var width = _store.Settings.ColumnWidths.TryGetValue(savedKey, out var saved) && saved > 20
                    ? saved
                    : EstimateWidth(columnInfo);
                var column = Ui.Column("c" + ci, header, width);
                column.ToolTipText = columnInfo?.TypeSummary ?? header;
                _grid.Columns.Add(column);
            }

            foreach (var row in set.Rows)
            {
                var values = new string[row.Length];
                for (var i = 0; i < row.Length; i++)
                {
                    // v4.42.5：NULL 显示成灰色斜体的 NULL，空字符串仍是空白，两者能分清
                    values[i] = row[i] is null or DBNull ? Ui.NullText : Ui.Preview(row[i]);
                }

                var index = _grid.Rows.Add(values);
                _grid.Rows[index].Tag = BuildRowValues(set.Columns, row);

                for (var i = 0; i < row.Length; i++)
                {
                    if (row[i] is null or DBNull)
                    {
                        var cell = _grid.Rows[index].Cells[i];
                        cell.Style.ForeColor = Ui.Muted;
                        cell.Style.Font = Ui.NullFont;
                    }
                }
            }

            _pageRows.AddRange(set.Rows.Select(r => BuildRowValues(set.Columns, r)));
        }

        _renderedTable = table;
        _grid.ResumeLayout();
        ApplySortGlyph();
    }

    private void ApplySortGlyph()
    {
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.HeaderCell.SortGlyphDirection = string.Equals(column.Name, _sortColumn, StringComparison.Ordinal)
                ? (_sortDescending ? SortOrder.Descending : SortOrder.Ascending)
                : SortOrder.None;
        }
    }

    private void UpdatePagingUi()
    {
        var pages = _rowCount == 0 ? 1 : (_rowCount + _pageSize - 1) / _pageSize;
        var current = _rowCount == 0 ? 1 : (_offset / _pageSize) + 1;
        _pageInfoLabel.Text = $"第 {current:N0}/{pages:N0} 页";
        _totalLabel.Text = $"共 {_rowCount:N0} 行";
        _firstButton.Enabled = _prevButton.Enabled = _offset > 0;
        _nextButton.Enabled = _lastButton.Enabled = _offset + _pageSize < _rowCount;
        SetRowStatus($"本页 {_grid.Rows.Count:N0} 行 · 共 {_rowCount:N0} 行");
    }

    private static Dictionary<string, object?> BuildRowValues(IReadOnlyList<string> columns, object?[] row)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < columns.Count && i < row.Length; i++)
        {
            values.TryAdd(columns[i], row[i]);
        }

        return values;
    }

    private static int EstimateWidth(ColumnInfo? column)
    {
        if (column is null)
        {
            return 150;
        }

        var type = column.DataType.ToLowerInvariant();
        if (column.IsBinary)
        {
            return 150;
        }

        if (type.Contains("date") || type.Contains("time"))
        {
            return 175;
        }

        if (ValueConverter.IsInteger(type))
        {
            return 90;
        }

        if (type.Contains("real") || type.Contains("float") || type.Contains("decimal") || type.Contains("numeric") || type.Contains("money"))
        {
            return 110;
        }

        return 200;
    }

    private async void OnGridColumnHeaderClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.ColumnIndex >= _grid.Columns.Count)
        {
            return;
        }

        var name = _grid.Columns[e.ColumnIndex].Name;
        if (string.Equals(_sortColumn, name, StringComparison.Ordinal))
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _sortColumn = name;
            _sortDescending = false;
        }

        await LoadPageAsync(reset: true);
    }
}

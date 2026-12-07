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
            foreach (var header in set.Columns)
            {
                var columnInfo = table.Columns.FirstOrDefault(c => string.Equals(c.Name, header, StringComparison.OrdinalIgnoreCase));
                var column = Ui.Column(header, header, EstimateWidth(columnInfo));
                column.ToolTipText = columnInfo?.TypeSummary ?? header;
                _grid.Columns.Add(column);
            }

            foreach (var row in set.Rows)
            {
                var values = new string[row.Length];
                for (var i = 0; i < row.Length; i++)
                {
                    values[i] = Ui.Preview(row[i]);
                }

                var index = _grid.Rows.Add(values);
                _grid.Rows[index].Tag = BuildRowValues(set.Columns, row);
            }

            _pageRows.AddRange(set.Rows.Select(r => BuildRowValues(set.Columns, r)));
        }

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

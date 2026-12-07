using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm
{
    private async Task AddRowAsync()
    {
        if (_connection is null || _provider is null || _table is null)
        {
            return;
        }

        if (!EnsureWritable())
        {
            return;
        }

        if (_table.Object.IsView)
        {
            Ui.ShowInfo(this, "视图不能直接插入数据。");
            return;
        }

        using var dialog = new RowEditorForm(_provider, _table, isInsert: true);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var affected = await QueryService.ExecuteCommandAsync(
                DataEditor.CreateInsertCommand(_connection, _provider, _table, dialog.Values));
            SetRowStatus($"已插入 {affected} 行");
            await LoadPageAsync(reset: false);
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "插入失败");
        }
    }

    private async void EditRow()
    {
        try
        {
            if (_connection is null || _provider is null || _table is null)
            {
                return;
            }

            if (!EnsureWritable())
            {
                return;
            }

            if (!_table.IsEditable)
            {
                Ui.ShowInfo(this, "该对象是视图或没有主键，无法安全编辑。");
                return;
            }

            if (_grid.CurrentRow?.Tag is not Dictionary<string, object?> row)
            {
                Ui.ShowInfo(this, "请先选中一行。");
                return;
            }

            if (!IsGridInSyncWithTable())
            {
                return;
            }

            var keys = BuildKeyValues(row);
            if (keys is null)
            {
                return;
            }

            using var dialog = new RowEditorForm(_provider, _table, isInsert: false, row);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            var affected = await QueryService.ExecuteCommandAsync(
                DataEditor.CreateUpdateCommand(_connection, _provider, _table, dialog.Values, keys));
            if (affected == 0)
            {
                // v4.42.5：以前 0 行也只写"已更新 0 行"，用户以为保存成功了
                SetRowStatus("没有更新到任何行——这行可能已被别人修改或删除，已重新加载");
                await LoadPageAsync(reset: false);
                return;
            }

            SetRowStatus($"已更新 {affected} 行");
            await LoadPageAsync(reset: false);
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "更新失败");
        }
    }

    private async Task DeleteRowAsync()
    {
        if (_connection is null || _provider is null || _table is null)
        {
            return;
        }

        if (!EnsureWritable())
        {
            return;
        }

        if (!_table.IsEditable)
        {
            Ui.ShowInfo(this, "该对象是视图或没有主键，无法删除行。");
            return;
        }

        if (!IsGridInSyncWithTable())
        {
            return;
        }

        if (_grid.CurrentRow?.Tag is not Dictionary<string, object?> row)
        {
            Ui.ShowInfo(this, "请先选中一行。");
            return;
        }

        var keys = BuildKeyValues(row);
        if (keys is null)
        {
            return;
        }

        var keyText = string.Join(", ", keys.Select(kv => $"{kv.Key}={Ui.Preview(kv.Value, 60)}"));
        var confirm = MessageBox.Show(this, $"确定删除这一行吗？\r\n{keyText}", "删除行",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var affected = await QueryService.ExecuteCommandAsync(
                DataEditor.CreateDeleteCommand(_connection, _provider, _table, keys));
            if (affected == 0)
            {
                SetRowStatus("没有删除任何行——这行可能已经被别人删掉了，已重新加载");
                await LoadPageAsync(reset: false);
                return;
            }

            SetRowStatus($"已删除 {affected} 行");
            await LoadPageAsync(reset: false);
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "删除失败");
        }
    }

    private Dictionary<string, object?>? BuildKeyValues(IReadOnlyDictionary<string, object?> row)
    {
        if (_table is null)
        {
            return null;
        }

        var keys = new Dictionary<string, object?>();
        foreach (var column in _table.PrimaryKeyColumns)
        {
            if (!row.TryGetValue(column.Name, out var value))
            {
                Ui.ShowError(this, $"行数据缺少主键列 {column.Name}，无法定位该行。");
                return null;
            }

            keys[column.Name] = value;
        }

        return keys;
    }

    private async void ExportPage()
    {
        if (_provider is null || _table is null || _grid.Columns.Count == 0)
        {
            Ui.ShowInfo(this, "当前没有可导出的数据。");
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出当前页",
            FileName = _table.Object.Name + "-page.csv",
            Filter = "CSV (*.csv)|*.csv|JSON (*.json)|*.json|SQL INSERT (*.sql)|*.sql|Markdown (*.md)|*.md",
            AddExtension = true,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var format = Path.GetExtension(dialog.FileName).ToLowerInvariant() switch
        {
            ".json" => ExportFormat.Json,
            ".sql" => ExportFormat.SqlInsert,
            ".md" => ExportFormat.Markdown,
            _ => ExportFormat.Csv,
        };

        try
        {
            var headers = _grid.Columns.Cast<DataGridViewColumn>().Select(c => c.Name).ToList();
            var rows = _pageRows
                .Select(r => headers.Select(h => r.TryGetValue(h, out var value) ? value : null).ToArray())
                .ToList();

            var content = ExportService.ToText(format, _provider, _table.Object.QualifiedName(_provider), headers, rows);
            await ExportService.WriteFileAsync(dialog.FileName, content);
            SetRowStatus($"已导出 {rows.Count:N0} 行到 {dialog.FileName}");
            Ui.ShowInfo(this, $"已导出 {rows.Count:N0} 行到：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "导出失败");
        }
    }

    private async Task ExportWholeTableAsync()
    {
        if (_connection is null || _provider is null || _table is null)
        {
            return;
        }

        if (!EnsureWritable())
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出整表",
            FileName = _table.Object.Name + ".csv",
            Filter = "CSV (*.csv)|*.csv",
            AddExtension = true,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var where = DataBrowser.BuildWhere(_provider, _table.Columns, _whereFilter, _keyword);
            var sql = "SELECT * FROM " + _table.Object.QualifiedName(_provider) +
                      (string.IsNullOrWhiteSpace(where) ? string.Empty : " WHERE " + where);
            var rows = await ExportService.ExportCsvFromQueryAsync(_connection, sql, dialog.FileName);
            SetRowStatus($"已导出 {rows:N0} 行到 {dialog.FileName}");
            Ui.ShowInfo(this, $"已导出 {rows:N0} 行到：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "导出失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>
    /// v4.42.5：网格里渲染的表和当前 _table 必须是同一张，否则编辑/删除会用错的主键列。
    /// 切表时数据加载失败就会走到这里。
    /// </summary>
    private bool IsGridInSyncWithTable()
    {
        if (_table is null || !ReferenceEquals(_renderedTable, _table))
        {
            SetRowStatus("当前显示的不是这张表的数据（可能加载失败）。请重新点击左侧表名后再操作。");
            return false;
        }

        return true;
    }
}

using DbViewer.Core;

namespace DbViewer.UI;

public sealed partial class MainForm
{
    private readonly List<QueryResultSet> _resultSets = new();

    private void RunSqlFromEditor()
    {
        if (!IsConnected || _connection is null || _provider is null)
        {
            Ui.ShowInfo(this, "请先连接数据库。");
            return;
        }

        var sql = SelectedSql();
        if (string.IsNullOrWhiteSpace(sql))
        {
            Ui.ShowInfo(this, "请先输入 SQL。");
            return;
        }

        _ = ExecuteSqlAsync(sql);
    }

    private string SelectedSql()
    {
        var selected = _sqlBox.SelectedText;
        return string.IsNullOrWhiteSpace(selected) ? _sqlBox.Text : selected;
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        if (_readOnly && SqlGuard.FindWriteStatement(sql) is { } writeWord)
        {
            MessageBox.Show(this,
                $"当前是只读保护模式，这段脚本里有 {writeWord} 语句，不能执行。\r\n\r\n" +
                "要写入数据：菜单「数据 → 只读保护」取消勾选，再重新连接一次。",
                "只读保护", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_connection is null || _provider is null)
        {
            return;
        }

        _queryCts?.Cancel();
        var cts = new CancellationTokenSource();
        _queryCts = cts;
        _runButton.Enabled = false;
        _cancelButton.Enabled = true;
        _sqlStatus.Text = "执行中…";
        _sqlStatus.ForeColor = Ui.Muted;
        SetRowStatus("正在执行 SQL…");

        try
        {
            var result = await QueryService.ExecuteAsync(_connection, sql, 5000, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            RenderResults(result, _provider);

            var summary = $"{result.Elapsed.TotalMilliseconds:N0} ms · {result.ResultSets.Count} 个结果集 · {result.TotalRows:N0} 行";
            if (result.RecordsAffected > 0)
            {
                summary += $" · 影响 {result.RecordsAffected:N0} 行";
            }

            if (result.ResultSets.Any(s => s.Truncated))
            {
                summary += " · 单结果集截断为 5000 行";
            }

            _sqlStatus.Text = summary;
            _sqlStatus.ForeColor = Ui.Muted;
            SetRowStatus(summary);
            AddHistory(sql, result.Elapsed, success: true);
        }
        catch (OperationCanceledException)
        {
            _sqlStatus.Text = "已取消";
            _sqlStatus.ForeColor = Color.DarkOrange;
            SetRowStatus("查询已取消");
        }
        catch (Exception ex)
        {
            _sqlStatus.Text = "执行失败：" + ex.Message;
            _sqlStatus.ForeColor = Color.Firebrick;
            SetRowStatus("SQL 执行失败");
            AddHistory(sql, TimeSpan.Zero, success: false);
            Ui.ShowError(this, Ui.Describe(ex), "SQL 执行失败");
        }
        finally
        {
            if (ReferenceEquals(_queryCts, cts))
            {
                _runButton.Enabled = true;
                _cancelButton.Enabled = false;
            }
        }
    }

    private void CancelQuery()
    {
        if (_queryCts is { IsCancellationRequested: false })
        {
            _queryCts.Cancel();
            _sqlStatus.Text = "正在取消…";
        }
    }

    private void RenderResults(QueryExecutionResult result, DbProvider provider)
    {
        _resultSets.Clear();
        _resultSets.AddRange(result.ResultSets);
        _resultTabs.TabPages.Clear();

        if (result.ResultSets.Count == 0)
        {
            var page = new TabPage("消息");
            page.Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16),
                Text = $"执行完成，影响 {result.RecordsAffected:N0} 行，用时 {result.Elapsed.TotalMilliseconds:N0} ms。",
            });
            _resultTabs.TabPages.Add(page);
            return;
        }

        for (var i = 0; i < result.ResultSets.Count; i++)
        {
            var set = result.ResultSets[i];
            var grid = new DataGridView();
            Ui.Style(grid);
            // v4.42.5：DataGridViewColumn.Name 必须唯一，而 join 后同名列（orders.id / customers.id）
            // 很常见 —— 以前直接用列名会抛「已添加具有相同名称的列」，整次查询被当成 SQL 写错。
            for (var ci = 0; ci < set.Columns.Count; ci++)
            {
                var header = set.Columns[ci];
                var col = Ui.Column("c" + ci, header, 150);
                col.HeaderCell.ToolTipText = header;
                grid.Columns.Add(col);
            }

            foreach (var row in set.Rows)
            {
                grid.Rows.Add(row.Select(value => Ui.Preview(value)).ToArray());
            }

            var page = new TabPage($"结果 {i + 1} ({set.Rows.Count:N0} 行)");
            page.Controls.Add(grid);
            if (set.Truncated)
            {
                page.Controls.Add(new Label
                {
                    Dock = DockStyle.Bottom,
                    Height = 24,
                    Text = "  结果已截断（最多显示 5000 行）。",
                    ForeColor = Color.DarkOrange,
                });
            }

            _resultTabs.TabPages.Add(page);
        }
    }

    private async void ExportCurrentResult()
    {
        var index = _resultTabs.SelectedIndex;
        if (index < 0 || index >= _resultSets.Count || _provider is null)
        {
            Ui.ShowInfo(this, "没有可导出的结果集。");
            return;
        }

        var set = _resultSets[index];
        using var dialog = new SaveFileDialog
        {
            Title = "导出结果",
            FileName = "result.csv",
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
            var content = ExportService.ToText(format, _provider, "result", set.Columns, set.Rows);
            await ExportService.WriteFileAsync(dialog.FileName, content);
            SetRowStatus($"已导出 {set.Rows.Count:N0} 行到 {dialog.FileName}");
            Ui.ShowInfo(this, $"已导出 {set.Rows.Count:N0} 行到：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            Ui.ShowError(this, Ui.Describe(ex), "导出失败");
        }
    }

    private void LoadHistoryList()
    {
        _historyList.BeginUpdate();
        _historyList.Items.Clear();
        foreach (var entry in _store.Settings.History)
        {
            _historyList.Items.Add(entry);
        }

        _historyList.EndUpdate();
    }

    private void LoadHistoryIntoEditor()
    {
        if (_historyList.SelectedItem is not QueryHistoryEntry entry)
        {
            return;
        }

        _sqlBox.Text = entry.Sql;
        _sqlBox.SelectionStart = _sqlBox.TextLength;
        SelectTab("sqlPage");
    }

    private void AddHistory(string sql, TimeSpan elapsed, bool success)
    {
        var entry = new QueryHistoryEntry
        {
            Sql = sql,
            ConnectionName = _current?.Name ?? string.Empty,
            ExecutedAtUtc = DateTime.UtcNow,
            ElapsedMs = (long)elapsed.TotalMilliseconds,
            Success = success,
        };

        try
        {
            _store.AddHistory(entry);
        }
        catch
        {
            // history persistence is best effort
        }

        _historyList.Items.Insert(0, entry);
        while (_historyList.Items.Count > 100)
        {
            _historyList.Items.RemoveAt(_historyList.Items.Count - 1);
        }
    }

    private void CopyEditorText()
    {
        var text = _sqlBox.SelectedText.Length > 0 ? _sqlBox.SelectedText : _sqlBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        Clipboard.SetText(text);
        SetRowStatus("SQL 已复制到剪贴板");
    }
}

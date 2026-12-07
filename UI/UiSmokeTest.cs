using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>Drives the real MainForm without user input to validate layout, connection, data binding and SQL execution.</summary>
public static class UiSmokeTest
{
    private static readonly StringBuilder Log = new();
    private static int _failures;

    public static int Run()
    {
        Ui.SuppressDialogs = true;
        ApplicationConfiguration.Initialize();

        // Never touch the real %APPDATA%\DbViewer: the smoke test gets a throw-away sandbox.
        var sandbox = Path.Combine(Path.GetTempPath(), "dbviewer-uitest-" + Environment.ProcessId);
        ConnectionStore.AppDataDir = sandbox;

        SeedSampleConnection();

        using var form = new MainForm();
        form.Show();
        Pump(2000);

        try
        {
            Verify("窗口尺寸", form.Width > 900 && form.Height > 600, $"{form.Width}x{form.Height}");
            Verify("测试配置隔离", ConnectionStore.AppDataDir == sandbox, ConnectionStore.AppDataDir);

            var tree = (TreeView)Field(form, "_tree")!;
            var tabs = (TabControl)Field(form, "_tabs")!;
            var grid = (DataGridView)Field(form, "_grid")!;
            var toolbar = (ToolStrip)Field(form, "_toolbar")!;
            var menu = (MenuStrip)Field(form, "_menu")!;

            Verify("页面结构", tabs.TabPages.Count == 4, string.Join(" / ", tabs.TabPages.Cast<TabPage>().Select(p => p.Text)));
            Verify("菜单栏 / 工具栏挂载",
                menu.Parent == form && menu.Visible && toolbar.Parent == form && toolbar.Visible,
                $"菜单 {menu.Parent?.GetType().Name ?? "未挂载"} / 工具栏 {toolbar.Parent?.GetType().Name ?? "未挂载"}");
            Verify("打开数据库入口",
                toolbar.Items.Cast<ToolStripItem>().Any(i => i.Text == "打开数据库…") &&
                menu.Items.Cast<ToolStripMenuItem>()
                    .SelectMany(i => i.DropDownItems.Cast<ToolStripItem>())
                    .Any(i => i is ToolStripMenuItem { ShortcutKeys: Keys.Control | Keys.O }),
                "工具栏 + Ctrl+O");
            Verify("自动连接", Field(form, "_connection") is not null, Field(form, "_connection") is null ? "未连接" : "已连接");
            Verify("对象树", tree.GetNodeCount(true) >= 6, $"{tree.GetNodeCount(true)} 个节点");

            var section = tree.Nodes.Count > 0 ? tree.Nodes[0] : null;
            var firstTable = section is { Nodes.Count: > 0 } ? section.Nodes[0] : null;
            Verify("表节点", firstTable?.Tag is DbObjectInfo, firstTable?.Text ?? "无");

            if (firstTable is not null)
            {
                firstTable.Expand();
                Pump(1200);
                Verify("列节点", firstTable.Nodes.Count > 0 && firstTable.Nodes[0].Text.Contains(':'), firstTable.Nodes.Count + " 个子节点");

                tree.SelectedNode = firstTable;
                Pump(2500);
                Verify("数据网格", grid.Rows.Count > 0, $"{grid.Rows.Count} 行 / {grid.Columns.Count} 列");
                Capture(form, "ui-smoke-data.png");

                tabs.SelectedIndex = 1;
                Pump(400);
                var columnsGrid = (DataGridView)Field(form, "_columnsGrid")!;
                Verify("表结构", columnsGrid.Rows.Count > 0, $"{columnsGrid.Rows.Count} 列");
                Capture(form, "ui-smoke-schema.png");
                RunDialogTests(form);
            }

            tabs.SelectedIndex = 2;
            Pump(200);
            var sqlBox = (RichTextBox)Field(form, "_sqlBox")!;
            sqlBox.Text = "SELECT status, COUNT(*) AS cnt FROM orders GROUP BY status ORDER BY status;";
            InvokeTask(form, "ExecuteSqlAsync", sqlBox.Text, 5000);
            var resultTabs = (TabControl)Field(form, "_resultTabs")!;
            Verify("SQL 结果", resultTabs.TabPages.Count == 1, $"{resultTabs.TabPages.Count} 个结果页");
            Capture(form, "ui-smoke-sql.png");
            RunSqlAssistUiTest(form);

            RunPagingTest(form, tree, section);
            RunOpenFileTest(form, sandbox, tree);
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine("FAIL  未捕获异常: " + ex);
        }
        finally
        {
            form.Close();
            WriteLog();
            CleanupSandbox(sandbox);
        }

        return _failures == 0 ? 0 : 1;
    }

    private static void RunSqlAssistUiTest(MainForm form)
    {
        try
        {
            var provider = Field(form, "_provider") as DbProvider;
            var sqlBox = (RichTextBox)Field(form, "_sqlBox")!;
            if (provider is null)
            {
                Verify("SQL 助手", false, "未连接数据库");
                return;
            }

            var menu = (MenuStrip)Field(form, "_menu")!;
            var shortcuts = menu.Items.Cast<ToolStripMenuItem>()
                .SelectMany(i => i.DropDownItems.OfType<ToolStripMenuItem>())
                .Select(i => i.ShortcutKeys)
                .ToList();
            Verify("SQL 助手菜单",
                shortcuts.Contains(Keys.Control | Keys.Shift | Keys.E) && shortcuts.Contains(Keys.F1),
                "Ctrl+Shift+E / F1");

            using (var help = new SqlHelpForm(provider))
            {
                help.Show();
                Pump(400);
                var tabs = help.Controls.OfType<TableLayoutPanel>()
                    .SelectMany(p => p.Controls.OfType<TabControl>())
                    .FirstOrDefault();
                Verify("SQL 帮助对话框", help.Visible && tabs is { TabPages.Count: 3 }, help.Text);
                Capture(help, "ui-smoke-sqlhelp.png");
                help.Close();
            }

            const string sql = "SELECT * FROM customers WHERE id > 1";
            var explanation = SqlExplainer.Explain(sql, provider);
            using (var explain = new SqlExplainForm(explanation, provider, sql))
            {
                explain.Show();
                Pump(500);
                var planBox = (TextBox)Field(explain, "_planBox")!;
                Verify("SQL 解释对话框",
                    explain.Visible && planBox.Text.Contains("EXPLAIN", StringComparison.Ordinal),
                    Ui.SqlPreview(planBox.Text, 80));
                Capture(explain, "ui-smoke-sqlexplain.png");
                explain.Close();
            }

            // Explaining without a selection targets the statement under the caret, not the whole script.
            sqlBox.Text = "SELECT * FROM customers;" + Environment.NewLine + "SELECT * FROM orders;";
            sqlBox.SelectionStart = sqlBox.Text.IndexOf("orders", StringComparison.Ordinal);
            sqlBox.SelectionLength = 0;
            var atCaret = (string?)typeof(MainForm)
                .GetMethod("SqlAtCaret", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(form, null);
            Verify("解释定位光标语句",
                atCaret is not null &&
                atCaret.Contains("orders", StringComparison.Ordinal) &&
                !atCaret.Contains("customers", StringComparison.Ordinal),
                Ui.SqlPreview(atCaret ?? "无", 40));

            sqlBox.Select(0, "SELECT * FROM customers".Length);
            var selectedAt = (string?)typeof(MainForm)
                .GetMethod("SqlAtCaret", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(form, null);
            Verify("解释优先使用选中文本", selectedAt == "SELECT * FROM customers",
                Ui.SqlPreview(selectedAt ?? "无", 40));

            var mainTabs = (TabControl)Field(form, "_tabs")!;
            mainTabs.SelectedIndex = 2;
            Pump(250);
            form.Activate();
            sqlBox.Focus();
            sqlBox.Text = "SELECT * FROM ";
            sqlBox.SelectionStart = sqlBox.TextLength;
            TypeText(form, sqlBox, "cus");
            Pump(500);

            var popup = Field(form, "_completionPopup");
            var count = popup is null ? 0 : (int)(popup.GetType().GetProperty("Count")?.GetValue(popup) ?? 0);
            Verify("输入触发补全", count > 0, count + " 个候选");
            Verify("补全不抢焦点", sqlBox.Focused, sqlBox.Focused ? "编辑器保持焦点" : "焦点被弹窗抢走");
            if (popup is Form { Visible: true })
            {
                // No activation here: the popup must not steal focus from the editor.
                CaptureScreen(form, "ui-smoke-sqlcompletion.png");
            }

            InvokeKey(form, sqlBox, Keys.Enter);
            Pump(250);
            Verify("Enter 接受补全", sqlBox.Text.EndsWith("customers", StringComparison.Ordinal),
                Ui.SqlPreview(sqlBox.Text, 40));

            // Esc has to close the popup and leave the text alone.
            TypeText(form, sqlBox, " w");
            Pump(400);
            var reopened = popup is null ? 0 : (int)(popup.GetType().GetProperty("Count")?.GetValue(popup) ?? 0);
            InvokeKey(form, sqlBox, Keys.Escape);
            Pump(150);
            var closed = popup is not Form { Visible: true };
            Verify("Esc 关闭补全", reopened > 0 && closed, reopened + " 个候选 → " + (closed ? "已关闭" : "仍打开"));

            // Ctrl+Space goes through the same entry point the menu and toolbar use.
            Invoke(form, "HideSqlCompletion");
            sqlBox.Text = "SELECT * FROM ";
            sqlBox.SelectionStart = sqlBox.TextLength;
            sqlBox.Focus();
            Invoke(form, "ShowSqlCompletion", true);
            Pump(300);
            var manual = popup is null ? 0 : (int)(popup.GetType().GetProperty("Count")?.GetValue(popup) ?? 0);
            Verify("Ctrl+Space 手动补全", manual > 0, manual + " 个候选");

            Invoke(form, "HideSqlCompletion");
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine("FAIL  SQL 助手测试: " + ex.Message);
        }
    }

    /// <summary>Feeds characters the way the editor sees them: text lands first, then the KeyPress handler runs.</summary>
    private static void TypeText(MainForm form, RichTextBox box, string text)
    {
        foreach (var ch in text)
        {
            box.SelectedText = ch.ToString();
            box.SelectionStart = box.TextLength;
            Invoke(form, "OnSqlEditorKeyPress", box, new KeyPressEventArgs(ch));
            Application.DoEvents();
        }

        Pump(150);
    }

    private static void InvokeKey(MainForm form, RichTextBox box, Keys key)
    {
        Invoke(form, "OnSqlEditorKeyDown", box, new KeyEventArgs(key));
    }

    private static void RunDialogTests(MainForm form)
    {
        try
        {
            var details = Field(form, "_table") as TableDetails;
            var provider = Field(form, "_provider") as DbProvider;
            if (details is null || provider is null)
            {
                Verify("行编辑对话框", false, "缺少表结构");
                return;
            }

            using (var editor = new RowEditorForm(provider, details, isInsert: true))
            {
                editor.Show();
                Pump(500);
                Verify("行编辑对话框", editor.Visible, editor.Text);
                Capture(editor, "ui-smoke-roweditor.png");
                editor.Close();
            }

            using (var connectionDialog = new ConnectionForm())
            {
                connectionDialog.Show();
                Pump(400);
                Verify("连接对话框", connectionDialog.Visible, connectionDialog.Text);
                Capture(connectionDialog, "ui-smoke-connection.png");
                connectionDialog.Close();
            }
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine("FAIL  对话框测试: " + ex.Message);
        }
    }

    private static void RunPagingTest(MainForm form, TreeView tree, TreeNode? section)
    {
        try
        {
            var tabs = (TabControl)Field(form, "_tabs")!;
            tabs.SelectedIndex = 0;
            Pump(400);

            var pageSizeBox = (ComboBox)Field(form, "_pageSizeBox")!;
            pageSizeBox.SelectedItem = 50;
            Pump(1500);

            var orders = section?.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Text == "orders");
            if (orders is null)
            {
                Verify("订单表", false, "未找到 orders");
                return;
            }

            tree.SelectedNode = orders;
            Pump(2200);
            LogState(form, "选中 orders 后");

            var grid = (DataGridView)Field(form, "_grid")!;
            Verify("第 1 页行数", grid.Rows.Count == 50, grid.Rows.Count + " 行");

            var next = (Button)Field(form, "_nextButton")!;
            Verify("下一页可用", next.Enabled, next.Enabled ? "可用" : "禁用");
            next.PerformClick();
            Pump(2000);
            LogState(form, "点击下一页后");

            var pageLabel = (Label)Field(form, "_pageInfoLabel")!;
            Verify("翻页到第 2 页", pageLabel.Text.Contains("2/"), pageLabel.Text);

            var searchBox = (TextBox)Field(form, "_searchBox")!;
            searchBox.Text = "shipped";
            var searchButton = (Button)Field(form, "_searchButton")!;
            searchButton.PerformClick();
            Pump(2200);

            var totalLabel = (Label)Field(form, "_totalLabel")!;
            Verify("关键字搜索", totalLabel.Text.Contains("行"), totalLabel.Text + " · " + pageLabel.Text);
            Capture(form, "ui-smoke-paging.png");
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine("FAIL  分页测试: " + ex.Message);
        }
    }

    private static void RunOpenFileTest(MainForm form, string sandbox, TreeView tree)
    {
        try
        {
            var scratch = Path.Combine(sandbox, "scratch.db");
            if (File.Exists(scratch))
            {
                File.Delete(scratch);
            }

            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = scratch }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "CREATE TABLE notes (id INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT NOT NULL);" +
                    "INSERT INTO notes (body) VALUES ('hello'), ('world');";
                command.ExecuteNonQuery();
            }

            InvokeTask(form, "OpenDatabaseFileAsync", scratch, 6000);

            var current = Field(form, "_current") as ConnectionInfo;
            Verify("打开数据库文件", current?.Name == "scratch", current?.Name ?? "未连接");
            Verify("打开后对象树", tree.GetNodeCount(true) >= 2, $"{tree.GetNodeCount(true)} 个节点");

            // keep the throw-away sandbox path out of the screenshot published in the docs
            ((ToolStripStatusLabel)Field(form, "_rowStatus")!).Text = "已打开 scratch.db";
            Capture(form, "ui-smoke-open.png");

            var missing = Path.Combine(sandbox, "missing-not-here.db");
            InvokeTask(form, "OpenDatabaseFileAsync", missing, 3000);
            Verify("打开缺失文件", ReferenceEquals(Field(form, "_current"), current), "保持原连接");
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine("FAIL  打开文件测试: " + ex.Message);
        }
    }

    private static void CleanupSandbox(string sandbox)
    {
        try
        {
            // pooled SQLite handles keep the files locked until the pool is dropped
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        catch
        {
            // nothing to release
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(sandbox))
                {
                    return;
                }

                Directory.Delete(sandbox, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(120);
            }
        }
    }

    private static void Invoke(MainForm form, string methodName, params object?[] arguments)
    {
        var method = typeof(MainForm).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (method is null)
        {
            _failures++;
            Log.AppendLine("FAIL  无法找到 " + methodName);
            return;
        }

        method.Invoke(form, arguments);
    }

    private static void InvokeTask(MainForm form, string methodName, string argument, int timeoutMs)
    {
        var method = typeof(MainForm).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (method?.Invoke(form, new object[] { argument }) is Task task)
        {
            PumpUntil(() => task.IsCompleted, timeoutMs);
            if (task.IsFaulted && task.Exception is not null)
            {
                _failures++;
                Log.AppendLine($"FAIL  {methodName}: {task.Exception.GetBaseException().Message}");
            }

            return;
        }

        _failures++;
        Log.AppendLine("FAIL  无法调用 " + methodName);
    }

    private static void SeedSampleConnection()
    {
        var path = SampleDatabase.CreateAsync(SampleDatabase.DefaultPath).GetAwaiter().GetResult();
        var store = new ConnectionStore();
        store.Load();

        var info = store.Connections.FirstOrDefault(c =>
            c.Provider == DbProviderKind.Sqlite &&
            string.Equals(SqlitePath(c.ConnectionString), path, StringComparison.OrdinalIgnoreCase));

        if (info is null)
        {
            info = new ConnectionInfo
            {
                Name = "示例数据库",
                Provider = DbProviderKind.Sqlite,
                ConnectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path }.ToString(),
            };
            store.Connections.Add(info);
            store.SaveConnections();
        }

        store.Settings.LastConnectionId = info.Id;
        store.SaveSettings();
    }

    private static string? SqlitePath(string connectionString)
    {
        try
        {
            return new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
        }
        catch
        {
            return null;
        }
    }

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    private static void LogState(MainForm form, string stage)
    {
        var table = Field(form, "_table") as TableDetails;
        var grid = (DataGridView)Field(form, "_grid")!;
        var label = (Label)Field(form, "_pageInfoLabel")!;
        var total = (Label)Field(form, "_totalLabel")!;
        var tree = (TreeView)Field(form, "_tree")!;
        Log.AppendLine(
            $"STATE {stage}: selected={tree.SelectedNode?.Text ?? "null"} ({(tree.SelectedNode?.Tag as DbObjectInfo)?.Name ?? "no-tag"}), " +
            $"table={table?.Object.DisplayName ?? "null"}, rows={Field(form, "_rowCount")}, " +
            $"offset={Field(form, "_offset")}, pageSize={Field(form, "_pageSize")}, grid={grid.Rows.Count}, " +
            $"label={label.Text}, total={total.Text}");
    }

    private static void Verify(string name, bool ok, string detail)
    {
        if (!ok)
        {
            _failures++;
        }

        Log.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}: {detail}");
    }

    private static void Capture(Form form, string fileName)
    {
        try
        {
            var path = Path.Combine(Directory.GetCurrentDirectory(), fileName);
            var bounds = VisibleBounds(form);
            using var bitmap = new Bitmap(bounds.Width, bounds.Height);
            if (form.Visible)
            {
                // DrawToBitmap leaves ToolStrip / MenuStrip blank, so grab the real screen pixels.
                var previousTopMost = form.TopMost;
                form.TopMost = true;
                form.Activate();
                Pump(250);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                }

                form.TopMost = previousTopMost;
            }
            else
            {
                form.DrawToBitmap(bitmap, new Rectangle(0, 0, bounds.Width, bounds.Height));
            }

            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            Log.AppendLine("SHOT  " + path);
        }
        catch (Exception ex)
        {
            Log.AppendLine("SHOT  失败: " + ex.Message);
        }
    }

    /// <summary>
    /// Copies the current screen pixels of a window without activating it, so overlays such as the
    /// completion popup are captured exactly as the user sees them.
    /// </summary>
    private static void CaptureScreen(Form window, string fileName)
    {
        try
        {
            var bounds = VisibleBounds(window);
            using var bitmap = new Bitmap(bounds.Width, bounds.Height);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            }

            var path = Path.Combine(Directory.GetCurrentDirectory(), fileName);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            Log.AppendLine("SHOT  " + path);
        }
        catch (Exception ex)
        {
            Log.AppendLine("SHOT  失败: " + ex.Message);
        }
    }

    /// <summary>Visible window frame (DWM drops the invisible resize border that makes captures bleed).</summary>
    private static Rectangle VisibleBounds(Form form)
    {
        if (DwmGetWindowAttribute(form.Handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var rect, Marshal.SizeOf<Rect>()) == 0)
        {
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (bounds is { Width: > 0, Height: > 0 })
            {
                return bounds;
            }
        }

        return form.Bounds;
    }

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    private static void Pump(int milliseconds)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }

        for (var i = 0; i < 10; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    private static void WriteLog()
    {
        var header = _failures == 0
            ? "UI SMOKE: ALL PASSED" + Environment.NewLine
            : $"UI SMOKE: {_failures} FAILED" + Environment.NewLine;
        var text = header + Log;
        try
        {
            File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "ui-smoke.log"), text);
        }
        catch
        {
            // console output is the fallback
        }

        Console.Out.Write(text);
        Console.Out.Flush();
    }
}

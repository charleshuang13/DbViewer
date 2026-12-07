using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DbViewer.Core;

/// <summary>Headless smoke test for the core layer (DbViewer.exe --selftest).</summary>
public static class SelfTest
{
    private static readonly StringBuilder Log = new();
    private static int _failures;

    public static async Task<int> RunAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dbviewer-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        var dbPath = Path.Combine(folder, "sample.db");
        var provider = ProviderCatalog.Get(DbProviderKind.Sqlite);

        try
        {
            await StepAsync("生成示例 SQLite 数据库", async () =>
            {
                await SampleDatabase.CreateAsync(dbPath);
                Check(File.Exists(dbPath), "数据库文件未创建");
            });

            await using var connection = provider.CreateConnection($"Data Source={dbPath};Mode=ReadWrite");
            await connection.OpenAsync();

            var schema = new SchemaService(provider);
            List<DbObjectInfo> objects = new();

            await StepAsync("读取表/视图列表", async () =>
            {
                objects = await schema.GetObjectsAsync(connection);
                Check(objects.Count == 5, $"期望 5 个对象，实际 {objects.Count}");
                Check(objects.Any(o => o.IsView && o.Name == "v_order_summary"), "未找到视图 v_order_summary");
            });

            await StepAsync("读取 customers 表结构", async () =>
            {
                var customers = objects.First(o => o.Name == "customers");
                var details = await schema.GetTableDetailsAsync(connection, customers);
                Check(details.Columns.Count == 5, $"期望 5 列，实际 {details.Columns.Count}");
                Check(details.PrimaryKeyColumns.Count == 1 && details.PrimaryKeyColumns[0].Name == "id", "主键识别错误");
                Check(details.IsEditable, "customers 应可编辑");
            });

            await StepAsync("原生 DDL 与生成 DDL", async () =>
            {
                var details = await schema.GetTableDetailsAsync(connection, objects.First(o => o.Name == "customers"));
                var native = await schema.TryGetNativeDdlAsync(connection, details);
                Check(native is not null && native.Contains("CREATE TABLE"), "原生 DDL 读取失败");
                var generated = DdlBuilder.Build(provider, details);
                Check(generated.Contains("CREATE TABLE"), "生成 DDL 失败");
                Check(generated.Contains("PRIMARY KEY"), "生成 DDL 缺少主键");
            });

            await StepAsync("执行多语句查询", async () =>
            {
                var result = await QueryService.ExecuteAsync(connection, "SELECT id, name FROM customers ORDER BY id; SELECT COUNT(*) AS total FROM orders;");
                Check(result.ResultSets.Count == 2, $"期望 2 个结果集，实际 {result.ResultSets.Count}");
                Check(result.ResultSets[0].Rows.Count == 40, "customers 行数不是 40");
                Check(result.ResultSets[1].Rows.Count == 1, "第二个结果集为空");
            });

            await StepAsync("分页 / 过滤 / 排序", async () =>
            {
                var details = await schema.GetTableDetailsAsync(connection, objects.First(o => o.Name == "customers"));
                var total = await ScalarAsync(connection, DataBrowser.BuildCountSql(provider, details, null, "example.com"));
                Check(total == 40, $"关键字过滤期望 40 行，实际 {total}");

                var pageSql = DataBrowser.BuildPageSql(provider, details, "id > 5", "example.com", "name", true, 0, 10);
                var page = await QueryService.ExecuteAsync(connection, pageSql);
                Check(page.ResultSets[0].Rows.Count == 10, "分页返回行数错误");

                var lastSql = DataBrowser.BuildPageSql(provider, details, null, null, null, false, 35, 10);
                var lastPage = await QueryService.ExecuteAsync(connection, lastSql);
                Check(lastPage.ResultSets[0].Rows.Count == 5, "最后一页行数错误");
            });

            await RunDataEditTestsAsync(connection, schema, objects);
            await RunExportTestsAsync(connection, schema, objects, provider, folder);
            RunConverterTests(provider);
            RunSqlAssistTests(provider);
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine("FAIL  未捕获异常: " + ex);
        }
        finally
        {
            WriteLog();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch
            {
                // temp folder cleanup is best effort
            }
        }

        return _failures == 0 ? 0 : 1;
    }

    private static async Task RunDataEditTestsAsync(System.Data.Common.DbConnection connection, SchemaService schema, List<DbObjectInfo> objects)
    {
        await StepAsync("插入 / 更新 / 删除行", async () =>
        {
            var provider = schema.Provider;
            var details = await schema.GetTableDetailsAsync(connection, objects.First(o => o.Name == "customers"));

            var values = new Dictionary<string, object?>
            {
                ["name"] = "自测用户",
                ["email"] = "selftest@example.com",
                ["city"] = "测试城市",
                ["created_at"] = new DateTime(2024, 5, 1, 8, 30, 0),
            };

            var inserted = await QueryService.ExecuteCommandAsync(DataEditor.CreateInsertCommand(connection, provider, details, values));
            Check(inserted == 1, "插入影响行数不是 1");

            var newId = await ScalarAsync(connection, "SELECT id FROM customers WHERE email = 'selftest@example.com'");
            Check(newId > 0, "未能取回新行主键");

            var keys = new Dictionary<string, object?> { ["id"] = newId };
            var update = new Dictionary<string, object?> { ["city"] = "新城市", ["email"] = "selftest@example.com" };
            var updated = await QueryService.ExecuteCommandAsync(DataEditor.CreateUpdateCommand(connection, provider, details, update, keys));
            Check(updated == 1, "更新影响行数不是 1");

            var updatedCity = (await QueryService.ExecuteAsync(connection, $"SELECT city FROM customers WHERE id = {newId}")).ResultSets[0].Rows[0][0] as string;
            Check(updatedCity == "新城市", "更新后的值不正确");

            var deleted = await QueryService.ExecuteCommandAsync(DataEditor.CreateDeleteCommand(connection, provider, details, keys));
            Check(deleted == 1, "删除影响行数不是 1");

            var remaining = await ScalarAsync(connection, "SELECT COUNT(*) FROM customers");
            Check(remaining == 40, $"删除后行数期望 40，实际 {remaining}");
        });
    }

    private static async Task RunExportTestsAsync(
        System.Data.Common.DbConnection connection,
        SchemaService schema,
        List<DbObjectInfo> objects,
        DbProvider provider,
        string folder)
    {
        await StepAsync("CSV / JSON / INSERT / Markdown 导出", async () =>
        {
            var result = await QueryService.ExecuteAsync(connection, "SELECT id, name, email FROM customers ORDER BY id");
            var set = result.ResultSets[0];

            var csv = ExportService.ToCsv(set.Columns, set.Rows);
            var csvLines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Check(csvLines.Length == 41, $"CSV 行数错误（应为表头 + 40 行，实际 {csvLines.Length}）");
            Check(csvLines[0].StartsWith("id,name,email", StringComparison.Ordinal), "CSV 表头错误");

            var json = ExportService.ToJson(set.Columns, set.Rows);
            using var document = System.Text.Json.JsonDocument.Parse(json);
            Check(document.RootElement.GetArrayLength() == 40, "JSON 行数错误");

            var details = await schema.GetTableDetailsAsync(connection, objects.First(o => o.Name == "customers"));
            var inserts = ExportService.ToSqlInserts(provider, details.Object.QualifiedName(provider), set.Columns, set.Rows);
            Check(inserts.Contains("INSERT INTO \"customers\""), "INSERT 脚本格式错误");

            var markdown = ExportService.ToMarkdown(set.Columns, set.Rows);
            Check(markdown.StartsWith("| id |"), "Markdown 表头错误");

            var path = Path.Combine(folder, "customers.csv");
            var rows = await ExportService.ExportCsvFromQueryAsync(connection, "SELECT * FROM customers ORDER BY id", path);
            Check(rows == 40, $"流式导出期望 40 行，实际 {rows}");
            Check(File.Exists(path), "导出文件不存在");
        });
    }

    private static void RunConverterTests(DbProvider provider)
    {
        Step("类型转换与 SQL 字面量", () =>
        {
            Check(ValueConverter.TryParse("42", "INTEGER", out var i, out _) && i is long l && l == 42, "整数解析失败");
            Check(!ValueConverter.TryParse("abc", "INTEGER", out _, out var error) && error is not null, "非法整数未被拒绝");
            Check(ValueConverter.TryParse("3.5", "REAL", out var d, out _) && d is double parsed && Math.Abs(parsed - 3.5) < 1e-9, "浮点解析失败");
            Check(ValueConverter.TryParse("2024-05-01 10:00:00", "DATETIME", out var dt, out _) && dt is DateTime, "日期解析失败");
            Check(ValueConverter.TryParse("true", "BOOLEAN", out var b, out _) && b is true, "布尔解析失败");
            Check(ValueConverter.TryParse("0x4142", "BLOB", out var bytes, out _) && bytes is byte[] buffer && buffer.Length == 2, "二进制解析失败");

            Check(provider.SqlLiteral("O'Brien") == "'O''Brien'", "字符串转义错误");
            Check(provider.SqlLiteral(null) == "NULL", "NULL 字面量错误");
            Check(provider.SqlLiteral(new DateTime(2024, 5, 1)) == "'2024-05-01 00:00:00.0000000'", "日期字面量错误");
            Check(provider.Quote("a\"b") == "\"a\"\"b\"", "标识符转义错误");
            Check(provider.BuildPagedSelect("*", "\"t\"", null, null, 10, 5) == "SELECT * FROM \"t\" LIMIT 5 OFFSET 10", "分页 SQL 错误");
        });
    }

    private static void RunSqlAssistTests(DbProvider provider)
    {
        var objects = new List<DbObjectInfo>
        {
            new() { Name = "customers" },
            new() { Name = "orders" },
            new() { Name = "v_summary", IsView = true },
        };

        var tableColumns = new Dictionary<string, IReadOnlyList<ColumnInfo>>(StringComparer.OrdinalIgnoreCase)
        {
            ["customers"] = new List<ColumnInfo>
            {
                new() { Name = "id", DataType = "INTEGER", IsPrimaryKey = true, Ordinal = 1 },
                new() { Name = "name", DataType = "TEXT", Ordinal = 2 },
            },
            ["orders"] = new List<ColumnInfo>
            {
                new() { Name = "total", DataType = "REAL", Ordinal = 1 },
            },
        };

        SqlCompletionResult Complete(string sql, DbProvider? target = null, int? caret = null) =>
            SqlCompletion.Complete(new SqlCompletionRequest
            {
                Sql = sql,
                Caret = caret ?? sql.Length,
                Provider = target ?? provider,
                Objects = objects,
                ColumnLookup = table => tableColumns.TryGetValue(table, out var columns) ? columns : null,
            });

        Step("SQL 分词与语句边界", () =>
        {
            const string sql = "SELECT id FROM t; -- 注释 ; 干扰\nSELECT 'a;b'";
            var tokens = SqlTokenizer.Tokenize(sql);
            Check(tokens.Any(t => t.Kind == SqlTokenKind.Comment), "未识别行注释");
            Check(tokens.Any(t => t.Kind == SqlTokenKind.Text), "未识别字符串字面量");
            var bounds = SqlTokenizer.StatementBounds(sql, sql.Length);
            var active = sql[bounds.Start..bounds.End];
            Check(active.Contains("SELECT 'a;b'", StringComparison.Ordinal), "最后一条语句边界错误");
            Check(!active.Contains("FROM t", StringComparison.Ordinal), "语句边界把前一条语句包含了进来");
            Check(SqlTokenizer.IsInsideCommentOrLiteral(tokens, sql.IndexOf("干扰", StringComparison.Ordinal)), "注释内部未识别");
            Check(SqlTokenizer.IsInsideCommentOrLiteral(tokens, sql.IndexOf("a;b", StringComparison.Ordinal)), "字符串内部未识别");
            Check(!SqlTokenizer.IsInsideCommentOrLiteral(tokens, 0), "语句开头被误判为注释");
        });

        Step("SQL 补全上下文", () =>
        {
            var start = Complete(string.Empty);
            Check(start.Context == SqlCompletionContext.StatementStart, "空编辑器应处于语句起始上下文");
            Check(start.Items.Any(i => i.Kind == SqlCompletionKind.Keyword && i.Name == "SELECT"), "语句起始缺少 SELECT");

            var from = Complete("SELECT * FROM ");
            Check(from.Context == SqlCompletionContext.TableName, "FROM 之后应为表名上下文");
            Check(from.Items.Any(i => i.Kind == SqlCompletionKind.Table && i.Name == "customers"), "表名候选缺少 customers");
            Check(from.Items.Any(i => i.Kind == SqlCompletionKind.View && i.Name == "v_summary"), "表名候选缺少视图");

            var qualified = Complete("SELECT c. FROM customers c", caret: "SELECT c.".Length);
            Check(qualified.Context == SqlCompletionContext.QualifiedColumn, "别名点号后应为列上下文");
            Check(qualified.Items.Select(i => i.Name).SequenceEqual(new[] { "id", "name" }), "别名列候选错误");

            var filtered = Complete("SELECT c.na FROM customers c", caret: "SELECT c.na".Length);
            Check(filtered.Items.Count == 1 && filtered.Items[0].Name == "name", "前缀过滤未生效");
        });

        Step("SQL 补全排序与提供程序过滤", () =>
        {
            var order = Complete("SELECT * FROM customers ORDER ");
            Check(order.Items.Count > 0 && order.Items[0].Name == "BY", "ORDER 之后应先提示 BY");

            var union = Complete("SELECT id FROM customers UNION ");
            Check(union.Items.Count > 0 && union.Items[0].Name == "ALL", "UNION 之后应先提示 ALL");

            var sqliteLike = Complete("SELECT * FROM customers LI");
            Check(sqliteLike.Items.Any(i => i.Name == "LIMIT"), "SQLite 应提示 LIMIT");

            var sqlServer = ProviderCatalog.Get(DbProviderKind.SqlServer);
            var sqlServerLike = Complete("SELECT * FROM customers LI", sqlServer);
            Check(sqlServerLike.Items.All(i => i.Name != "LIMIT"), "SQL Server 不应提示 LIMIT");
            var sqlServerTop = Complete("SELECT * FROM customers TO", sqlServer);
            Check(sqlServerTop.Items.Any(i => i.Name == "TOP"), "SQL Server 应提示 TOP");
        });

        Step("v4.42.5 回归（别名 / LIKE 转义 / 只读守卫）", () =>
        {
            // FROM t AS x 的别名以前登记不上，导致 c. 的补全永远为空
            var asAlias = Complete("SELECT c. FROM customers AS c", caret: "SELECT c.".Length);
            Check(asAlias.Items.Any(i => i.Name == "id"), "FROM t AS x 的别名未登记");

            var columns = new List<ColumnInfo> { new() { Name = "name", DataType = "text", Ordinal = 0 } };
            var sqlite = ProviderCatalog.Get(DbProviderKind.Sqlite);
            var where = DataBrowser.BuildWhere(sqlite, columns, null, "50%");
            Check(where is not null && where.Contains("ESCAPE", StringComparison.Ordinal), "LIKE 缺少 ESCAPE 子句");
            Check(where!.Contains("\\%", StringComparison.Ordinal), "LIKE 未转义 %");
            var where2 = DataBrowser.BuildWhere(sqlite, columns, null, "a_b");
            Check(where2!.Contains("\\_", StringComparison.Ordinal), "LIKE 未转义 _");

            // SQL Server 的字面量要带 N 前缀；MySQL 要转义反斜杠（默认 sql_mode 下它是转义符）
            var sqlServer = ProviderCatalog.Get(DbProviderKind.SqlServer);
            Check(sqlServer.SqlLiteral("中文").StartsWith("N'", StringComparison.Ordinal), "SQL Server 字面量缺 N 前缀");
            var mysql = ProviderCatalog.Get(DbProviderKind.MySql);
            Check(mysql.SqlLiteral("C:\\temp").Contains("\\\\", StringComparison.Ordinal), "MySQL 未转义反斜杠");

            // 只读守卫：写语句要认出来，字符串/注释里的关键字不能误报
            Check(SqlGuard.FindWriteStatement("SELECT 1; UPDATE t SET a = 1") == "UPDATE", "只读守卫漏掉 UPDATE");
            Check(SqlGuard.FindWriteStatement("DELETE FROM t") == "DELETE", "只读守卫漏掉 DELETE");
            Check(SqlGuard.FindWriteStatement("SELECT 'UPDATE' AS s") is null, "只读守卫误判字符串里的 UPDATE");
            Check(SqlGuard.FindWriteStatement("WITH x AS (SELECT 1) UPDATE t SET a = 1") == "UPDATE", "CTE 后的 UPDATE 未拦");
            Check(SqlGuard.FindWriteStatement("SELECT * FROM t") is null, "纯查询被误判为写");
        });

        Step("SQL 语句解释", () =>
        {
            var select = SqlExplainer.Explain("SELECT * FROM customers");
            Check(select.Statements.Count == 1 && select.Statements[0].Kind == "SELECT", "SELECT 语句识别错误");
            Check(select.Statements[0].Warnings.Any(w => w.Contains("SELECT *", StringComparison.Ordinal)), "未提示 SELECT *");
            Check(select.Statements[0].Details.Any(d => d.Contains("customers", StringComparison.Ordinal)), "未说明数据源");

            var join = SqlExplainer.Explain("SELECT id FROM customers c JOIN orders o ON o.id = c.id");
            Check(join.Statements[0].Details.Any(d => d.Contains("JOIN orders", StringComparison.Ordinal)), "JOIN 未解释");

            var noJoinCondition = SqlExplainer.Explain("SELECT id FROM customers c JOIN orders o");
            Check(noJoinCondition.Statements[0].Warnings.Any(w => w.Contains("笛卡尔积", StringComparison.Ordinal)), "缺少 ON 未提示");

            var cartesian = SqlExplainer.Explain("SELECT * FROM customers, orders");
            Check(cartesian.Warnings.Any(w => w.Contains("笛卡尔积", StringComparison.Ordinal)), "逗号连接未提示");

            var update = SqlExplainer.Explain("UPDATE customers SET name = 'x'");
            Check(update.Statements[0].Warnings.Any(w => w.Contains("没有 WHERE", StringComparison.Ordinal)), "UPDATE 无 WHERE 未提示");

            var delete = SqlExplainer.Explain("DELETE FROM customers WHERE id > 3");
            Check(delete.Statements[0].Kind == "DELETE" &&
                  delete.Statements[0].Details.Any(d => d.Contains("过滤条件", StringComparison.Ordinal)), "DELETE 解释缺少过滤条件");

            var multi = SqlExplainer.Explain("SELECT 1; UPDATE customers SET name = 'x' WHERE id = 1");
            Check(multi.Statements.Count == 2 && multi.Summary.Contains("共 2 条", StringComparison.Ordinal), "多语句解释错误");

            var insert = SqlExplainer.Explain("INSERT INTO customers (id, name) VALUES (1, 'a'), (2, 'b')");
            Check(insert.Statements[0].Summary.Contains("2 行", StringComparison.Ordinal), "INSERT 行数识别错误");

            var cte = SqlExplainer.Explain("WITH recent AS (SELECT * FROM orders) SELECT id FROM recent");
            Check(cte.Statements[0].Kind.StartsWith("WITH", StringComparison.Ordinal), "WITH 语句识别错误");

            var plan = SqlExplainer.BuildPlanSql("SELECT 1; SELECT 2", provider);
            Check(plan.StartsWith("EXPLAIN QUERY PLAN", StringComparison.Ordinal) &&
                  !plan.Contains("SELECT 2", StringComparison.Ordinal), "SQLite 计划语句错误");
        });
    }

    private static async Task<long> ScalarAsync(System.Data.Common.DbConnection connection, string sql)
    {
        using var cmd = SchemaService.CreateCommand(connection, sql);
        var value = await cmd.ExecuteScalarAsync();
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static async Task StepAsync(string name, Func<Task> action)
    {
        try
        {
            await action();
            Log.AppendLine("PASS  " + name);
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static void Step(string name, Action action)
    {
        try
        {
            action();
            Log.AppendLine("PASS  " + name);
        }
        catch (Exception ex)
        {
            _failures++;
            Log.AppendLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void WriteLog()
    {
        var header = _failures == 0
            ? "SELFTEST: ALL PASSED" + Environment.NewLine
            : $"SELFTEST: {_failures} FAILED" + Environment.NewLine;
        var text = header + Log;
        try
        {
            File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "selftest.log"), text);
        }
        catch
        {
            // console output below is enough
        }

        Console.Out.Write(text);
        Console.Out.Flush();
    }
}

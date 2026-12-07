namespace DbViewer.Core;

public enum SqlCompletionKind
{
    Column,
    Table,
    View,
    Function,
    Keyword,
}

public sealed class SqlCompletionItem
{
    public string Name { get; init; } = string.Empty;
    public string Display { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public SqlCompletionKind Kind { get; init; }
    public string InsertText { get; init; } = string.Empty;
    public int CaretOffset { get; init; }

    public override string ToString() => Display;
}

public enum SqlCompletionContext
{
    General,
    StatementStart,
    TableName,
    Expression,
    QualifiedColumn,
}

public sealed class SqlCompletionRequest
{
    public string Sql { get; init; } = string.Empty;
    public int Caret { get; init; }
    public DbProvider? Provider { get; init; }
    public IReadOnlyList<DbObjectInfo> Objects { get; init; } = Array.Empty<DbObjectInfo>();
    public Func<string, IReadOnlyList<ColumnInfo>?>? ColumnLookup { get; init; }
    public string? DefaultTable { get; init; }
    public int Limit { get; init; } = 80;
}

public sealed class SqlCompletionResult
{
    public string Prefix { get; init; } = string.Empty;
    public int ReplaceStart { get; init; }
    public int ReplaceLength { get; init; }
    public SqlCompletionContext Context { get; init; }
    public IReadOnlyList<SqlCompletionItem> Items { get; init; } = Array.Empty<SqlCompletionItem>();
    public IReadOnlyList<string> ReferencedTables { get; init; } = Array.Empty<string>();

    public bool HasItems => Items.Count > 0;
}

/// <summary>
/// Context aware completion for the SQL editor: keywords, functions, tables/views and columns.
/// The engine is pure (no WinForms) so it can be covered by the headless self test.
/// </summary>
public static class SqlCompletion
{
    private const int All = 0x0F;
    private const int Sqlite = 1 << (int)DbProviderKind.Sqlite;
    private const int SqlServer = 1 << (int)DbProviderKind.SqlServer;
    private const int MySql = 1 << (int)DbProviderKind.MySql;
    private const int PostgreSql = 1 << (int)DbProviderKind.PostgreSql;

    private sealed record KeywordEntry(string Word, int Mask);

    private sealed record FunctionEntry(string Name, string Signature, string Detail, int Mask);

    private static readonly KeywordEntry[] Keywords =
    {
        new("SELECT", All), new("DISTINCT", All), new("ALL", All), new("FROM", All), new("WHERE", All),
        new("REPLACE", Sqlite | MySql),
        new("AND", All), new("OR", All), new("NOT", All), new("NULL", All), new("IS", All), new("IN", All),
        new("LIKE", All), new("ILIKE", PostgreSql), new("BETWEEN", All), new("EXISTS", All), new("AS", All),
        new("JOIN", All), new("INNER", All), new("LEFT", All), new("RIGHT", All), new("FULL", All),
        new("OUTER", All), new("CROSS", All), new("NATURAL", All), new("ON", All), new("USING", All),
        new("GROUP", All), new("BY", All), new("HAVING", All), new("ORDER", All), new("ASC", All), new("DESC", All),
        new("LIMIT", Sqlite | MySql | PostgreSql), new("OFFSET", All), new("TOP", SqlServer), new("FETCH", All),
        new("NEXT", All), new("ROWS", All), new("ONLY", All), new("NULLS", All), new("FIRST", All), new("LAST", All),
        new("UNION", All), new("EXCEPT", All), new("INTERSECT", All),
        new("INSERT", All), new("INTO", All), new("VALUES", All), new("UPDATE", All), new("SET", All),
        new("DELETE", All), new("RETURNING", Sqlite | PostgreSql),
        new("CREATE", All), new("TABLE", All), new("VIEW", All), new("INDEX", All), new("UNIQUE", All),
        new("ALTER", All), new("DROP", All), new("TRUNCATE", SqlServer | MySql),
        new("PRIMARY", All), new("KEY", All), new("FOREIGN", All), new("REFERENCES", All), new("CONSTRAINT", All),
        new("CHECK", All), new("DEFAULT", All), new("AUTOINCREMENT", Sqlite),
        new("CASE", All), new("WHEN", All), new("THEN", All), new("ELSE", All), new("END", All),
        new("WITH", All), new("RECURSIVE", All), new("OVER", All), new("PARTITION", All), new("WINDOW", All),
        new("EXPLAIN", All), new("ANALYZE", All), new("BEGIN", All), new("COMMIT", All), new("ROLLBACK", All),
        new("TRANSACTION", All), new("PRAGMA", Sqlite), new("VACUUM", Sqlite), new("ATTACH", Sqlite),
        new("REINDEX", Sqlite), new("SHOW", MySql), new("DESCRIBE", MySql), new("USE", MySql),
    };

    private static readonly HashSet<string> StatementStartWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "WITH", "CREATE", "ALTER", "DROP", "EXPLAIN",
        "PRAGMA", "VACUUM", "ANALYZE", "BEGIN", "COMMIT", "ROLLBACK", "SHOW", "DESCRIBE",
        "TRUNCATE", "REPLACE", "ATTACH",
    };

    private static readonly HashSet<string> TableIntroducers = new(StringComparer.OrdinalIgnoreCase)
    {
        "FROM", "JOIN", "INTO", "UPDATE", "TABLE", "VIEW", "INDEX",
    };

    private static readonly HashSet<string> ExpressionIntroducers = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WHERE", "ON", "AND", "OR", "NOT", "BY", "HAVING", "SET", "VALUES", "USING",
        "WHEN", "THEN", "ELSE", "CASE", "DISTINCT", "ALL", "AS", "RETURNING", "LIMIT", "OFFSET",
        "TOP", "IN", "LIKE", "ILIKE", "BETWEEN", "IS", "EXISTS", "OVER", "PARTITION",
    };

    private static readonly FunctionEntry[] Functions =
    {
        new("COUNT", "(expr)", "聚合 · 统计行数", All),
        new("SUM", "(expr)", "聚合 · 求和", All),
        new("AVG", "(expr)", "聚合 · 平均值", All),
        new("MIN", "(expr)", "聚合 · 最小值", All),
        new("MAX", "(expr)", "聚合 · 最大值", All),
        new("GROUP_CONCAT", "(expr, separator)", "聚合 · 拼接字符串", Sqlite | MySql),
        new("STRING_AGG", "(expr, separator)", "聚合 · 拼接字符串", PostgreSql | SqlServer),
        new("TOTAL", "(expr)", "聚合 · 求和（NULL 视为 0）", Sqlite),
        new("ABS", "(x)", "数学 · 绝对值", All),
        new("ROUND", "(x, digits)", "数学 · 四舍五入", All),
        new("CEILING", "(x)", "数学 · 向上取整", SqlServer | MySql | PostgreSql),
        new("FLOOR", "(x)", "数学 · 向下取整", All),
        new("POWER", "(x, y)", "数学 · 幂运算", SqlServer | MySql | PostgreSql),
        new("SQRT", "(x)", "数学 · 平方根", SqlServer | MySql | PostgreSql),
        new("MOD", "(x, y)", "数学 · 取余", MySql | PostgreSql),
        new("COALESCE", "(a, b, ...)", "空值 · 返回第一个非 NULL", All),
        new("NULLIF", "(a, b)", "空值 · 相等时返回 NULL", All),
        new("IFNULL", "(a, b)", "空值 · a 为 NULL 时返回 b", Sqlite | MySql),
        new("ISNULL", "(expr, replacement)", "空值 · NULL 替换", SqlServer),
        new("GREATEST", "(a, b, ...)", "比较 · 最大值", MySql | PostgreSql),
        new("LEAST", "(a, b, ...)", "比较 · 最小值", MySql | PostgreSql),
        new("LENGTH", "(s)", "字符串 · 长度", Sqlite | MySql | PostgreSql),
        new("LEN", "(s)", "字符串 · 长度", SqlServer),
        new("LOWER", "(s)", "字符串 · 转小写", All),
        new("UPPER", "(s)", "字符串 · 转大写", All),
        new("TRIM", "(s)", "字符串 · 去两端空格", All),
        new("LTRIM", "(s)", "字符串 · 去左侧空格", All),
        new("RTRIM", "(s)", "字符串 · 去右侧空格", All),
        new("REPLACE", "(s, from, to)", "字符串 · 替换", All),
        new("SUBSTR", "(s, start, length)", "字符串 · 截取", Sqlite | MySql | PostgreSql),
        new("SUBSTRING", "(s, start, length)", "字符串 · 截取", SqlServer | MySql | PostgreSql),
        new("INSTR", "(s, sub)", "字符串 · 子串位置", Sqlite | MySql),
        new("CHARINDEX", "(sub, s)", "字符串 · 子串位置", SqlServer),
        new("POSITION", "(sub IN s)", "字符串 · 子串位置", PostgreSql),
        new("CONCAT", "(a, b, ...)", "字符串 · 连接", SqlServer | MySql | PostgreSql),
        new("PRINTF", "(format, ...)", "字符串 · 格式化", Sqlite),
        new("CURRENT_DATE", string.Empty, "日期 · 当前日期", All),
        new("CURRENT_TIME", string.Empty, "日期 · 当前时间", All),
        new("CURRENT_TIMESTAMP", string.Empty, "日期 · 当前日期时间", All),
        new("NOW", "()", "日期 · 当前日期时间", MySql | PostgreSql),
        new("DATE", "(s)", "日期 · 取日期部分", Sqlite | MySql),
        new("DATETIME", "(s)", "日期 · 取日期时间", Sqlite),
        new("STRFTIME", "(format, s)", "日期 · 格式化（SQLite）", Sqlite),
        new("JULIANDAY", "(s)", "日期 · 儒略日", Sqlite),
        new("DATE_TRUNC", "('day', ts)", "日期 · 截断到指定精度", PostgreSql),
        new("TO_CHAR", "(value, format)", "日期 · 格式化", PostgreSql),
        new("EXTRACT", "(field FROM value)", "日期 · 提取字段", MySql | PostgreSql),
        new("GETDATE", "()", "日期 · 当前日期时间", SqlServer),
        new("DATEADD", "(part, n, date)", "日期 · 日期加减", SqlServer),
        new("DATEDIFF", "(part, start, end)", "日期 · 日期差", MySql | SqlServer),
        new("CAST", "(expr AS type)", "转换 · 类型转换", All),
        new("CONVERT", "(type, expr)", "转换 · 类型转换", SqlServer | MySql),
        new("ROW_NUMBER", "() OVER (...)", "窗口 · 行号", All),
        new("RANK", "() OVER (...)", "窗口 · 排名（并列跳号）", All),
        new("DENSE_RANK", "() OVER (...)", "窗口 · 排名（并列不跳号）", All),
        new("LAG", "(expr, n) OVER (...)", "窗口 · 上一行", All),
        new("LEAD", "(expr, n) OVER (...)", "窗口 · 下一行", All),
    };

    public static SqlCompletionResult Complete(SqlCompletionRequest request)
    {
        var sql = request.Sql ?? string.Empty;
        var caret = Math.Clamp(request.Caret, 0, sql.Length);
        var tokens = SqlTokenizer.Tokenize(sql);
        if (SqlTokenizer.IsInsideCommentOrLiteral(tokens, caret))
        {
            return new SqlCompletionResult
            {
                ReplaceStart = caret,
                Context = SqlCompletionContext.General,
            };
        }

        var wordStart = caret;
        while (wordStart > 0 && SqlTokenizer.IsIdentifierPart(sql[wordStart - 1]))
        {
            wordStart--;
        }

        var wordEnd = caret;
        while (wordEnd < sql.Length && SqlTokenizer.IsIdentifierPart(sql[wordEnd]))
        {
            wordEnd++;
        }

        var prefix = sql[wordStart..caret];

        string? qualifier = null;
        if (wordStart > 0 && sql[wordStart - 1] == '.')
        {
            var qualifierEnd = wordStart - 1;
            var qualifierStart = qualifierEnd;
            while (qualifierStart > 0 &&
                   (SqlTokenizer.IsIdentifierPart(sql[qualifierStart - 1]) || sql[qualifierStart - 1] == '.'))
            {
                qualifierStart--;
            }

            if (qualifierStart < qualifierEnd)
            {
                qualifier = sql[qualifierStart..qualifierEnd];
            }
        }

        var (statementStart, statementEnd) = SqlTokenizer.StatementBounds(sql, caret);
        var statementTokens = tokens
            .Where(t => t.Start >= statementStart && t.End <= statementEnd)
            .ToList();

        SqlToken? previous = null;
        foreach (var token in statementTokens)
        {
            if (token.IsTrivia)
            {
                continue;
            }

            if (token.End <= wordStart)
            {
                previous = token;
            }
            else
            {
                break;
            }
        }

        var context = ResolveContext(previous, qualifier);
        var aliasMap = BuildAliasMap(statementTokens);
        var referenced = BuildReferencedTables(aliasMap);

        var items = BuildCandidates(request, context, aliasMap, referenced, previous, qualifier);
        return new SqlCompletionResult
        {
            Prefix = prefix,
            ReplaceStart = wordStart,
            ReplaceLength = wordEnd - wordStart,
            Context = context,
            Items = Filter(items, prefix, Math.Max(1, request.Limit)),
            ReferencedTables = referenced,
        };
    }

    private static SqlCompletionContext ResolveContext(SqlToken? previous, string? qualifier)
    {
        if (!string.IsNullOrEmpty(qualifier))
        {
            return SqlCompletionContext.QualifiedColumn;
        }

        if (previous is not { } prev)
        {
            return SqlCompletionContext.StatementStart;
        }

        if (prev.IsSymbol(";"))
        {
            return SqlCompletionContext.StatementStart;
        }

        if (!prev.IsWord)
        {
            return prev.IsSymbol(",") || prev.IsSymbol("(") || prev.IsSymbol(".")
                ? SqlCompletionContext.Expression
                : SqlCompletionContext.General;
        }

        if (TableIntroducers.Contains(prev.Upper))
        {
            return SqlCompletionContext.TableName;
        }

        if (ExpressionIntroducers.Contains(prev.Upper))
        {
            return SqlCompletionContext.Expression;
        }

        return SqlCompletionContext.General;
    }

    private static readonly HashSet<string> ClauseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "GROUP", "ORDER", "HAVING", "LIMIT", "OFFSET", "UNION", "EXCEPT", "INTERSECT",
        "SET", "VALUES", "RETURNING", "WINDOW", "FETCH", "FOR", "ON", "USING", "AS",
    };

    /// <summary>Maps aliases (and table names) to the table they refer to so "c." can resolve to customers.</summary>
    private static Dictionary<string, string> BuildAliasMap(IReadOnlyList<SqlToken> tokens)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var significant = tokens.Where(t => !t.IsTrivia).ToList();
        var depth = 0;
        var inFrom = false;
        var expectingTable = false;
        var expectingAlias = false;
        var aliasOnly = false;
        string? lastTable = null;

        for (var i = 0; i < significant.Count; i++)
        {
            var token = significant[i];

            if (token.IsSymbol("("))
            {
                depth++;
                continue;
            }

            if (token.IsSymbol(")"))
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (depth > 0)
            {
                continue;
            }

            if (token.IsSymbol(","))
            {
                if (inFrom)
                {
                    expectingTable = true;
                }

                continue;
            }

            if (!token.IsWord)
            {
                continue;
            }

            var upper = token.Upper;

            if (aliasOnly)
            {
                if (lastTable is not null)
                {
                    map[token.Text] = lastTable;
                }

                aliasOnly = false;
                continue;
            }

            if (upper is "FROM" or "JOIN" or "INTO" or "UPDATE")
            {
                inFrom = true;
                expectingTable = true;
                expectingAlias = false;
                continue;
            }

            // v4.42.5：FROM t AS x —— AS 必须先于子句判断消费掉。
            // 以前 ClauseWords 里含 "AS"，走到下面就把 expectingAlias 清成 false，
            // 于是 aliasOnly 那行成了不可达代码，`c.` 的补全永远为空。
            if (expectingAlias && upper == "AS")
            {
                aliasOnly = true;
                continue;
            }

            if (ClauseWords.Contains(upper))
            {
                inFrom = false;
                expectingTable = false;
                expectingAlias = false;
                continue;
            }

            if (expectingTable)
            {
                if (upper is "SELECT" or "WITH")
                {
                    expectingTable = false;
                    continue;
                }

                var name = token.Text;
                while (i + 2 < significant.Count && significant[i + 1].IsSymbol(".") && significant[i + 2].IsWord)
                {
                    name = name + "." + significant[i + 2].Text;
                    i += 2;
                }

                lastTable = name;
                map[name] = name;
                var shortName = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
                map[shortName] = name;
                expectingTable = false;
                expectingAlias = true;
                continue;
            }

            if (expectingAlias)
            {
                expectingAlias = false;
                if (upper == "AS")
                {
                    aliasOnly = true;
                    continue;
                }

                if (ClauseWords.Contains(upper) || IsJoinModifier(upper))
                {
                    continue;
                }

                if (lastTable is not null)
                {
                    map[token.Text] = lastTable;
                }
            }
        }

        return map;
    }

    private static bool IsJoinModifier(string word) =>
        word is "JOIN" or "INNER" or "LEFT" or "RIGHT" or "FULL" or "OUTER" or "CROSS" or "NATURAL";

    private static string ResolveQualifier(IReadOnlyDictionary<string, string> aliasMap, string qualifier)
    {
        var cleaned = qualifier.Trim('"', '[', ']', '`');
        if (aliasMap.TryGetValue(cleaned, out var table))
        {
            return table;
        }

        var dot = cleaned.LastIndexOf('.');
        if (dot >= 0 && aliasMap.TryGetValue(cleaned[(dot + 1)..], out table))
        {
            return table;
        }

        return cleaned;
    }

    private static IReadOnlyList<string> BuildReferencedTables(IReadOnlyDictionary<string, string> aliasMap)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var table in aliasMap.Values)
        {
            if (seen.Add(table))
            {
                result.Add(table);
            }
        }

        return result;
    }

    private static List<SqlCompletionItem> BuildCandidates(
        SqlCompletionRequest request,
        SqlCompletionContext context,
        IReadOnlyDictionary<string, string> aliasMap,
        IReadOnlyList<string> referenced,
        SqlToken? previous,
        string? qualifier)
    {
        var mask = MaskFor(request.Provider);
        var items = new List<SqlCompletionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(SqlCompletionItem item)
        {
            if (seen.Add(item.Kind + "|" + item.Name))
            {
                items.Add(item);
            }
        }

        void AddColumns(IEnumerable<string> tables)
        {
            foreach (var table in tables)
            {
                var columns = request.ColumnLookup?.Invoke(table);
                if (columns is null)
                {
                    continue;
                }

                foreach (var column in columns.OrderBy(c => c.Ordinal))
                {
                    var type = string.IsNullOrWhiteSpace(column.DataType) ? "未知类型" : column.DataType;
                    Add(new SqlCompletionItem
                    {
                        Name = column.Name,
                        Display = column.Name,
                        Detail = "列 · " + type + (column.IsPrimaryKey ? " · PK" : string.Empty),
                        Kind = SqlCompletionKind.Column,
                        InsertText = InsertableName(column.Name, request.Provider),
                    });
                }
            }
        }

        void AddTables()
        {
            foreach (var obj in request.Objects
                         .OrderBy(o => o.IsView)
                         .ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Add(new SqlCompletionItem
                {
                    Name = obj.Name,
                    Display = obj.DisplayName,
                    Detail = obj.IsView ? "视图" : "表",
                    Kind = obj.IsView ? SqlCompletionKind.View : SqlCompletionKind.Table,
                    InsertText = QualifiedInsertName(obj, request.Provider),
                });
            }
        }

        void AddFunctions()
        {
            foreach (var function in Functions.Where(f => (f.Mask & mask) != 0))
            {
                Add(new SqlCompletionItem
                {
                    Name = function.Name,
                    Display = function.Name + function.Signature,
                    Detail = "函数 · " + function.Detail,
                    Kind = SqlCompletionKind.Function,
                    InsertText = function.Signature.Length == 0 ? function.Name : function.Name + "(",
                });
            }
        }

        void AddKeywords(bool statementFirst = false)
        {
            if (statementFirst)
            {
                foreach (var entry in Keywords.Where(k => (k.Mask & mask) != 0 && StatementStartWords.Contains(k.Word)))
                {
                    Add(KeywordItem(entry));
                }
            }

            foreach (var entry in Keywords.Where(k => (k.Mask & mask) != 0 &&
                                                      (!statementFirst || !StatementStartWords.Contains(k.Word))))
            {
                Add(KeywordItem(entry));
            }
        }

        switch (context)
        {
            case SqlCompletionContext.QualifiedColumn:
                AddColumns(new[] { ResolveQualifier(aliasMap, qualifier ?? string.Empty) });
                break;
            case SqlCompletionContext.TableName:
                AddTables();
                AddKeywords();
                break;
            case SqlCompletionContext.StatementStart:
                AddKeywords(statementFirst: true);
                break;
            case SqlCompletionContext.Expression:
                // v4.42.5：没有 FROM 时（裸 `SELECT `）用当前数据页那张表的列兜底。
                // DefaultTable 一直由编辑器传进来，但以前从没被读过。
                if (referenced.Count == 0 && !string.IsNullOrWhiteSpace(request.DefaultTable))
                {
                    AddColumns(new[] { request.DefaultTable! });
                }
                else
                {
                    AddColumns(referenced);
                }

                AddFunctions();
                AddKeywords();
                break;
            default:
                AddColumns(referenced);
                AddTables();
                AddFunctions();
                AddKeywords();
                break;
        }

        if (previous is { IsWord: true } prevWord && BoostFollowUps(prevWord.Upper) is { } followUps)
        {
            var front = new List<SqlCompletionItem>();
            foreach (var word in followUps)
            {
                var entry = Keywords.FirstOrDefault(k => k.Word == word && (k.Mask & mask) != 0);
                if (entry is not null)
                {
                    front.Add(KeywordItem(entry));
                }
            }

            if (front.Count > 0)
            {
                var frontKeys = front.Select(i => i.Kind + "|" + i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return front.Concat(items.Where(i => !frontKeys.Contains(i.Kind + "|" + i.Name))).ToList();
            }
        }

        return items;
    }

    private static string[]? BoostFollowUps(string word) => word switch
    {
        "ORDER" or "GROUP" => new[] { "BY" },
        "LEFT" or "RIGHT" or "FULL" or "INNER" or "CROSS" or "OUTER" or "NATURAL" => new[] { "JOIN", "OUTER" },
        "UNION" => new[] { "ALL" },
        "IS" => new[] { "NULL", "NOT" },
        "NOT" => new[] { "NULL", "IN", "LIKE", "EXISTS", "BETWEEN" },
        _ => null,
    };

    private static SqlCompletionItem KeywordItem(KeywordEntry entry) => new()
    {
        Name = entry.Word,
        Display = entry.Word,
        Detail = "关键字",
        Kind = SqlCompletionKind.Keyword,
        InsertText = entry.Word,
    };

    private static IReadOnlyList<SqlCompletionItem> Filter(
        IReadOnlyList<SqlCompletionItem> items,
        string prefix,
        int limit)
    {
        if (items.Count == 0)
        {
            return Array.Empty<SqlCompletionItem>();
        }

        if (prefix.Length == 0)
        {
            return items.Take(limit).ToList();
        }

        var starts = new List<SqlCompletionItem>();
        var contains = new List<SqlCompletionItem>();
        foreach (var item in items)
        {
            if (item.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                item.Display.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                starts.Add(item);
            }
            else if (item.Display.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            {
                contains.Add(item);
            }
        }

        return starts.Concat(contains).Take(limit).ToList();
    }

    private static int MaskFor(DbProvider? provider) => provider is null ? All : 1 << (int)provider.Kind;

    private static string InsertableName(string name, DbProvider? provider)
    {
        if (string.IsNullOrEmpty(name) || provider is null || !NeedsQuoting(name))
        {
            return name;
        }

        return provider.Quote(name);
    }

    private static bool NeedsQuoting(string name)
    {
        if (!(char.IsLetter(name[0]) || name[0] is '_' or '#' or '@'))
        {
            return true;
        }

        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '#' or '@' or '$'))
            {
                return true;
            }
        }

        return false;
    }

    private static string QualifiedInsertName(DbObjectInfo obj, DbProvider? provider)
    {
        if (string.IsNullOrEmpty(obj.Schema))
        {
            return InsertableName(obj.Name, provider);
        }

        return InsertableName(obj.Schema, provider) + "." + InsertableName(obj.Name, provider);
    }
}

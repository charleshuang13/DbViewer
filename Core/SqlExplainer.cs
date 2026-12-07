using System.Globalization;
using System.Text;

namespace DbViewer.Core;

public sealed class SqlExplanationStatement
{
    public int Index { get; set; }
    public string Kind { get; set; } = "SQL";
    public string Summary { get; set; } = string.Empty;
    public List<string> Details { get; } = new();
    public List<string> Warnings { get; } = new();
}

public sealed class SqlExplanation
{
    public string Sql { get; init; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<SqlExplanationStatement> Statements { get; } = new();
    public IReadOnlyList<string> Warnings => Statements.SelectMany(s => s.Warnings).ToList();
    public bool IsEmpty => Statements.Count == 0;

    public string ToPlainText()
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(Summary))
        {
            builder.AppendLine(Summary);
        }

        foreach (var statement in Statements)
        {
            builder.AppendLine();
            builder.AppendLine($"语句 {statement.Index} · {statement.Kind}");
            if (!string.IsNullOrWhiteSpace(statement.Summary))
            {
                builder.AppendLine("  " + statement.Summary);
            }

            foreach (var detail in statement.Details)
            {
                builder.AppendLine("  · " + detail);
            }

            foreach (var warning in statement.Warnings)
            {
                builder.AppendLine("  ⚠ " + warning);
            }
        }

        return builder.ToString().TrimEnd();
    }
}

/// <summary>
/// Produces a plain language explanation of a SQL script: what each statement touches, how it
/// filters/sorts/limits and which risky patterns it contains. It never executes anything.
/// </summary>
public static class SqlExplainer
{
    private static readonly HashSet<string> AggregateFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "COUNT", "SUM", "AVG", "MIN", "MAX", "TOTAL", "GROUP_CONCAT", "STRING_AGG",
    };

    private static readonly HashSet<string> JoinModifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "LEFT", "RIGHT", "FULL", "INNER", "OUTER", "CROSS", "NATURAL",
    };

    private static readonly HashSet<string> ClauseBoundaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "GROUP", "HAVING", "ORDER", "LIMIT", "OFFSET", "UNION", "EXCEPT", "INTERSECT",
        "WINDOW", "RETURNING", "FETCH",
    };

    public static SqlExplanation Explain(string? sql, DbProvider? provider = null)
    {
        var text = sql ?? string.Empty;
        var explanation = new SqlExplanation { Sql = text };
        var index = 0;
        foreach (var (start, end) in SplitStatements(text))
        {
            var statementText = text[start..end].Trim();
            if (statementText.Length == 0)
            {
                continue;
            }

            var tokens = SqlTokenizer.Tokenize(statementText).Where(t => !t.IsTrivia).ToList();
            if (tokens.Count == 0)
            {
                continue;
            }

            index++;
            var statement = new SqlExplanationStatement { Index = index };
            ExplainStatement(statementText, tokens, statement);
            explanation.Statements.Add(statement);
        }

        explanation.Summary = BuildSummary(explanation.Statements);
        return explanation;
    }

    private static string BuildSummary(IReadOnlyList<SqlExplanationStatement> statements)
    {
        if (statements.Count == 0)
        {
            return "没有可解释的语句。";
        }

        var groups = statements
            .GroupBy(s => s.Kind)
            .Select(g => $"{g.Key} {g.Count()} 条")
            .ToList();
        return $"共 {statements.Count} 条语句：" + string.Join("、", groups);
    }

    private static void ExplainStatement(string sql, List<SqlToken> tokens, SqlExplanationStatement statement)
    {
        var first = tokens[0].IsWord ? tokens[0].Upper : string.Empty;
        switch (first)
        {
            case "SELECT":
            case "VALUES":
                statement.Kind = "SELECT";
                ExplainSelect(sql, tokens, statement);
                break;
            case "WITH":
                ExplainWith(sql, tokens, statement);
                break;
            case "INSERT":
            case "REPLACE":
                ExplainInsert(sql, tokens, statement, first);
                break;
            case "UPDATE":
                ExplainUpdate(sql, tokens, statement);
                break;
            case "DELETE":
                ExplainDelete(sql, tokens, statement);
                break;
            case "CREATE":
            case "ALTER":
            case "DROP":
                ExplainDdl(sql, tokens, statement, first);
                break;
            default:
                statement.Kind = first.Length > 0 ? first : "SQL";
                statement.Summary = $"{statement.Kind} 语句。";
                statement.Details.Add("语句预览：" + Preview(sql, 200));
                if (first is "TRUNCATE" or "VACUUM")
                {
                    statement.Warnings.Add($"{first} 会影响整张表/整个数据库，执行前请确认。");
                }

                break;
        }
    }

    private static List<(int Start, int End)> SplitStatements(string sql)
    {
        var result = new List<(int Start, int End)>();
        var depth = 0;
        var start = 0;
        foreach (var token in SqlTokenizer.Tokenize(sql))
        {
            if (token.IsTrivia)
            {
                continue;
            }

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

            if (token.IsSymbol(";") && depth == 0)
            {
                result.Add((start, token.Start));
                start = token.End;
            }
        }

        if (start < sql.Length)
        {
            result.Add((start, sql.Length));
        }

        return result;
    }

    public static string FirstStatement(string? sql)
    {
        var text = sql ?? string.Empty;
        foreach (var (start, end) in SplitStatements(text))
        {
            var candidate = text[start..end].Trim();
            if (candidate.Length == 0)
            {
                continue;
            }

            if (SqlTokenizer.Tokenize(candidate).Any(t => !t.IsTrivia))
            {
                return candidate.TrimEnd(';', ' ', '\r', '\n', '\t');
            }
        }

        return string.Empty;
    }

    private static void ExplainSelect(string sql, List<SqlToken> tokens, SqlExplanationStatement statement)
    {
        var depths = ComputeDepths(tokens);
        var fromIndex = FindTop(tokens, depths, "FROM");
        var whereIndex = FindTop(tokens, depths, "WHERE");
        var groupIndex = FindTop(tokens, depths, "GROUP");
        var havingIndex = FindTop(tokens, depths, "HAVING");
        var orderIndex = FindTop(tokens, depths, "ORDER");
        var limitIndex = FindTop(tokens, depths, "LIMIT");
        var offsetIndex = FindTop(tokens, depths, "OFFSET");
        var setIndex = FindFirstTop(tokens, depths, 0, "UNION", "EXCEPT", "INTERSECT");
        var topIndex = FindTop(tokens, depths, "TOP");

        var listStart = 1;
        while (listStart < tokens.Count && tokens[listStart].IsWord && tokens[listStart].Upper is "DISTINCT" or "ALL")
        {
            listStart++;
        }

        listStart = SkipTopClause(tokens, depths, listStart);

        var listEnd = fromIndex >= 0 ? fromIndex : setIndex >= 0 ? setIndex : tokens.Count;
        if (listEnd < listStart)
        {
            listEnd = listStart;
        }

        var selectItems = SplitTopLevel(tokens, depths, listStart, listEnd)
            .Select(range => Slice(sql, tokens, range.Start, range.End))
            .Where(item => item.Length > 0)
            .ToList();

        var references = new List<(string Table, string? Alias)>();
        if (fromIndex >= 0)
        {
            var fromEnd = NextClauseStart(tokens, depths, fromIndex + 1);
            foreach (var range in SplitTopLevel(tokens, depths, fromIndex + 1, fromEnd))
            {
                var raw = Slice(sql, tokens, range.Start, range.End);
                if (raw.Length == 0)
                {
                    continue;
                }

                var reference = ParseTableRef(raw);
                if (reference.Table.Length > 0)
                {
                    references.Add(reference);
                }
            }
        }

        var joinCount = 0;
        var joinsWithoutCondition = 0;
        if (fromIndex >= 0)
        {
            var fromEnd = NextClauseStart(tokens, depths, fromIndex + 1);
            for (var i = fromIndex + 1; i < fromEnd; i++)
            {
                if (depths[i] != 0 || !tokens[i].Is("JOIN"))
                {
                    continue;
                }

                joinCount++;
                var rangeEnd = NextClauseStart(tokens, depths, i + 1);
                var nextJoin = FindTop(tokens, depths, "JOIN", i + 1);
                if (nextJoin >= 0 && nextJoin < rangeEnd)
                {
                    rangeEnd = nextJoin;
                }

                var conditionIndex = -1;
                for (var j = i + 1; j < rangeEnd; j++)
                {
                    if (depths[j] == 0 && (tokens[j].Is("ON") || tokens[j].Is("USING")))
                    {
                        conditionIndex = j;
                        break;
                    }
                }

                var modifierWords = new List<string>();
                for (var k = i - 1; k > fromIndex && modifierWords.Count < 2; k--)
                {
                    if (!tokens[k].IsWord || !JoinModifiers.Contains(tokens[k].Upper))
                    {
                        break;
                    }

                    modifierWords.Insert(0, tokens[k].Upper);
                }

                var modifier = modifierWords.Count > 0 ? string.Join(" ", modifierWords) + " " : string.Empty;
                var isCrossOrNatural = modifierWords.Contains("CROSS") || modifierWords.Contains("NATURAL");
                var (targetName, _) = ReadQualified(tokens, i + 1);
                var detail = $"{modifier}JOIN {targetName}";
                if (conditionIndex >= 0)
                {
                    detail += "（" + Preview(Slice(sql, tokens, conditionIndex, rangeEnd), 90) + "）";
                }
                else if (!isCrossOrNatural)
                {
                    joinsWithoutCondition++;
                }

                statement.Details.Add("连接：" + detail);
            }
        }

        var allColumns = selectItems.Any(item => item == "*" || item.EndsWith(".*", StringComparison.Ordinal));
        var aggregateNames = selectItems
            .SelectMany(item => SqlTokenizer.Tokenize(item)
                .Where(t => t.IsWord && AggregateFunctions.Contains(t.Upper))
                .Select(t => t.Upper))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        statement.Kind = "SELECT";
        statement.Summary = references.Count == 0
            ? "常量查询，不读取任何表。"
            : $"从 {string.Join("、", references.Select(r => r.Table))} 读取"
              + (allColumns ? "全部列" : $"{selectItems.Count} 列")
              + (whereIndex >= 0 ? "，带过滤条件" : string.Empty)
              + (orderIndex >= 0 ? "，排序输出" : string.Empty)
              + "。";

        if (references.Count == 0)
        {
            statement.Details.Add("数据源：无 FROM 子句（常量或表达式查询）。");
        }
        else
        {
            foreach (var reference in references)
            {
                statement.Details.Add("数据源：" + reference.Table +
                                      (string.IsNullOrEmpty(reference.Alias) ? string.Empty : $"（别名 {reference.Alias}）"));
            }
        }

        if (selectItems.Count == 0)
        {
            statement.Warnings.Add("SELECT 列表为空，语句可能不完整。");
        }
        else if (allColumns)
        {
            statement.Details.Add("SELECT 列表：*（全部列）");
        }
        else
        {
            statement.Details.Add("SELECT 列表：" + Preview(string.Join(", ", selectItems), 160));
        }

        if (aggregateNames.Count > 0)
        {
            statement.Details.Add("聚合：" + string.Join("、", aggregateNames) + "（先分组再计算）。");
        }

        if (joinCount > 0)
        {
            statement.Details.Add($"连接次数：{joinCount} 个 JOIN。");
        }

        if (whereIndex >= 0)
        {
            var whereEnd = NextClauseStart(tokens, depths, whereIndex + 1);
            var conditionCount = 1;
            for (var i = whereIndex + 1; i < whereEnd; i++)
            {
                if (depths[i] == 0 && tokens[i].IsWord && tokens[i].Upper is "AND" or "OR")
                {
                    conditionCount++;
                }
            }

            statement.Details.Add($"过滤条件：{Preview(Slice(sql, tokens, whereIndex + 1, whereEnd), 160)}（约 {conditionCount} 个条件）");
        }

        if (groupIndex >= 0)
        {
            var groupEnd = NextClauseStart(tokens, depths, groupIndex + 1);
            statement.Details.Add("分组：" + Preview(Slice(sql, tokens, groupIndex + 1, groupEnd), 120));
        }

        if (havingIndex >= 0)
        {
            var havingEnd = NextClauseStart(tokens, depths, havingIndex + 1);
            statement.Details.Add("分组过滤：" + Preview(Slice(sql, tokens, havingIndex + 1, havingEnd), 120));
        }

        if (orderIndex >= 0)
        {
            var orderEnd = NextClauseStart(tokens, depths, orderIndex + 1);
            statement.Details.Add("排序：" + Preview(Slice(sql, tokens, orderIndex + 1, orderEnd), 120));
        }

        if (limitIndex >= 0)
        {
            var limitEnd = NextClauseStart(tokens, depths, limitIndex + 1);
            statement.Details.Add("限制：最多 " + Preview(Slice(sql, tokens, limitIndex + 1, limitEnd), 40) + " 行。");
        }

        if (topIndex >= 0)
        {
            var value = topIndex + 1 < tokens.Count ? tokens[topIndex + 1].Text : "N";
            statement.Details.Add("限制：TOP " + value + "。");
        }

        if (offsetIndex >= 0)
        {
            var offsetEnd = NextClauseStart(tokens, depths, offsetIndex + 1);
            statement.Details.Add("跳过：" + Preview(Slice(sql, tokens, offsetIndex + 1, offsetEnd), 40) + " 行。");
        }

        if (setIndex >= 0)
        {
            statement.Details.Add("集合运算：" + tokens[setIndex].Upper + " 组合多个查询结果。");
        }

        if (references.Count > 0 && limitIndex < 0 && topIndex < 0 && setIndex < 0)
        {
            statement.Details.Add("未限制返回行数（没有 LIMIT / TOP），大表上可能一次返回很多数据。");
        }

        statement.Details.Add("执行顺序：FROM → WHERE → GROUP BY → HAVING → SELECT → ORDER BY → LIMIT");

        if (allColumns)
        {
            statement.Warnings.Add("使用 SELECT * 会读取全部列，表很宽或含 BLOB 列时建议只取需要的列。");
        }

        if (joinsWithoutCondition > 0)
        {
            statement.Warnings.Add($"{joinsWithoutCondition} 个 JOIN 缺少 ON / USING 条件，可能产生笛卡尔积。");
        }

        if (references.Count > 1 && whereIndex < 0)
        {
            statement.Warnings.Add("FROM 中以逗号连接了多张表却没有 WHERE，可能产生笛卡尔积。");
        }
    }

    private static void ExplainUpdate(string sql, List<SqlToken> tokens, SqlExplanationStatement statement)
    {
        var depths = ComputeDepths(tokens);
        var setIndex = FindTop(tokens, depths, "SET");
        var whereIndex = FindTop(tokens, depths, "WHERE");
        var fromIndex = FindTop(tokens, depths, "FROM");
        var returningIndex = FindTop(tokens, depths, "RETURNING");
        var tableEnd = setIndex > 0 ? setIndex : tokens.Count;
        var tableSlice = Slice(sql, tokens, 1, tableEnd);
        var (table, alias) = ParseTableRef(tableSlice);
        if (table.Length == 0)
        {
            table = tableSlice;
        }

        var assignmentEnd = whereIndex >= 0 ? whereIndex : fromIndex >= 0 ? fromIndex : tokens.Count;
        var assignments = setIndex >= 0
            ? SplitTopLevel(tokens, depths, setIndex + 1, assignmentEnd).Count
            : 0;

        statement.Kind = "UPDATE";
        statement.Summary = $"修改 {OrUnknown(table)}"
                            + (assignments > 0 ? $"，共 {assignments} 个字段" : "的若干字段")
                            + (whereIndex >= 0 ? "，只影响满足 WHERE 的行。" : "，会影响整张表的全部行！");

        statement.Details.Add("目标表：" + OrUnknown(table) +
                              (string.IsNullOrEmpty(alias) ? string.Empty : $"（别名 {alias}）"));

        if (setIndex >= 0)
        {
            var setEnd = assignmentEnd;
            statement.Details.Add("更新赋值：" + Preview(Slice(sql, tokens, setIndex + 1, setEnd), 160));
        }
        else
        {
            statement.Warnings.Add("没有找到 SET 子句，UPDATE 语句不完整。");
        }

        if (whereIndex >= 0)
        {
            var whereEnd = NextClauseStart(tokens, depths, whereIndex + 1);
            statement.Details.Add("过滤条件：" + Preview(Slice(sql, tokens, whereIndex + 1, whereEnd), 160));
        }

        if (fromIndex > 0)
        {
            var fromEnd = NextClauseStart(tokens, depths, fromIndex + 1);
            statement.Details.Add("关联数据：" + Preview(Slice(sql, tokens, fromIndex + 1, fromEnd), 120));
        }

        if (returningIndex >= 0)
        {
            var returningEnd = NextClauseStart(tokens, depths, returningIndex + 1);
            statement.Details.Add("返回列：" + Preview(Slice(sql, tokens, returningIndex + 1, returningEnd), 120));
        }

        if (whereIndex < 0)
        {
            statement.Warnings.Add("UPDATE 没有 WHERE 条件，会修改整张表，执行前请确认。");
        }
    }

    private static void ExplainDelete(string sql, List<SqlToken> tokens, SqlExplanationStatement statement)
    {
        var depths = ComputeDepths(tokens);
        var fromIndex = FindTop(tokens, depths, "FROM");
        var usingIndex = FindTop(tokens, depths, "USING");
        var whereIndex = FindTop(tokens, depths, "WHERE");
        var returningIndex = FindTop(tokens, depths, "RETURNING");
        var tableStart = fromIndex >= 0 ? fromIndex + 1 : 1;
        var tableEnd = whereIndex >= 0 ? whereIndex : tokens.Count;
        if (usingIndex >= 0 && usingIndex < tableEnd)
        {
            tableEnd = usingIndex;
        }

        var tableSlice = Slice(sql, tokens, tableStart, tableEnd);
        var (table, alias) = ParseTableRef(tableSlice);
        if (table.Length == 0)
        {
            table = tableSlice;
        }

        statement.Kind = "DELETE";
        statement.Summary = whereIndex >= 0
            ? $"删除 {OrUnknown(table)} 中满足 WHERE 条件的行。"
            : $"删除 {OrUnknown(table)} 的全部行（没有 WHERE 条件）！";

        statement.Details.Add("目标表：" + OrUnknown(table) +
                              (string.IsNullOrEmpty(alias) ? string.Empty : $"（别名 {alias}）"));

        if (whereIndex >= 0)
        {
            var whereEnd = NextClauseStart(tokens, depths, whereIndex + 1);
            statement.Details.Add("过滤条件：" + Preview(Slice(sql, tokens, whereIndex + 1, whereEnd), 160));
        }

        if (usingIndex >= 0)
        {
            var usingEnd = NextClauseStart(tokens, depths, usingIndex + 1);
            statement.Details.Add("关联数据：" + Preview(Slice(sql, tokens, usingIndex + 1, usingEnd), 120));
        }

        if (returningIndex >= 0)
        {
            var returningEnd = NextClauseStart(tokens, depths, returningIndex + 1);
            statement.Details.Add("返回列：" + Preview(Slice(sql, tokens, returningIndex + 1, returningEnd), 120));
        }

        if (whereIndex < 0)
        {
            statement.Warnings.Add("DELETE 没有 WHERE 条件，会删除表中的全部数据，执行前请确认。");
        }
        else
        {
            statement.Details.Add("建议先用相同的 WHERE 条件执行 SELECT COUNT(*) 确认影响行数。");
        }
    }

    private static void ExplainInsert(string sql, List<SqlToken> tokens, SqlExplanationStatement statement, string verb)
    {
        var depths = ComputeDepths(tokens);
        var intoIndex = FindTop(tokens, depths, "INTO");
        var valuesIndex = FindFirstTop(tokens, depths, 0, "VALUES", "VALUE");
        var selectIndex = FindTop(tokens, depths, "SELECT");
        var defaultIndex = FindTop(tokens, depths, "DEFAULT");
        var returningIndex = FindTop(tokens, depths, "RETURNING");
        var onIndex = FindFirstTop(tokens, depths, 0, "ON", "IGNORE");

        var tableStart = intoIndex >= 0 ? intoIndex + 1 : 1;
        var tableEnd = tokens.Count;
        foreach (var candidate in new[] { valuesIndex, selectIndex, defaultIndex, returningIndex, onIndex })
        {
            if (candidate > tableStart && candidate < tableEnd)
            {
                tableEnd = candidate;
            }
        }

        var tableSlice = Slice(sql, tokens, tableStart, tableEnd);
        var (table, _) = ParseTableRef(tableSlice);
        if (table.Length == 0)
        {
            table = tableSlice;
        }

        statement.Kind = verb;
        if (valuesIndex >= 0)
        {
            var rows = 0;
            for (var i = valuesIndex + 1; i < tokens.Count; i++)
            {
                if (depths[i] == 0 && tokens[i].IsSymbol("("))
                {
                    rows++;
                }
            }

            statement.Summary = $"向 {OrUnknown(table)} 插入 {(rows > 1 ? $"{rows} 行" : "1 行")}数据。";
            statement.Details.Add("数据来源：VALUES 字面量。");
        }
        else if (selectIndex >= 0)
        {
            statement.Summary = $"把查询结果插入到 {OrUnknown(table)}。";
            statement.Details.Add("数据来源：SELECT 查询结果。");
        }
        else if (defaultIndex >= 0)
        {
            statement.Summary = $"向 {OrUnknown(table)} 插入一行默认值。";
            statement.Details.Add("数据来源：DEFAULT VALUES。");
        }
        else
        {
            statement.Summary = $"向 {OrUnknown(table)} 插入数据。";
            statement.Details.Add("语句预览：" + Preview(sql, 160));
        }

        statement.Details.Add("目标表：" + OrUnknown(table));

        var parenIndex = -1;
        for (var i = tableStart; i < tableEnd; i++)
        {
            if (depths[i] == 0 && tokens[i].IsSymbol("("))
            {
                parenIndex = i;
                break;
            }
        }

        if (parenIndex >= 0)
        {
            var close = FindMatchingParen(tokens, depths, parenIndex);
            var columnEnd = close > parenIndex ? close : tableEnd;
            var columnCount = SplitTopLevel(tokens, depths, parenIndex + 1, columnEnd).Count;
            statement.Details.Add($"目标列（{columnCount} 个）：" + Preview(Slice(sql, tokens, parenIndex + 1, columnEnd), 160));
        }
        else if (selectIndex < 0)
        {
            statement.Warnings.Add("没有指定列清单，插入值会按表的列顺序匹配，表结构变化时容易出错。");
        }

        if (onIndex >= 0)
        {
            statement.Details.Add("冲突处理：" + Preview(Slice(sql, tokens, onIndex, Math.Min(onIndex + 8, tokens.Count)), 80));
        }

        if (returningIndex >= 0)
        {
            var returningEnd = NextClauseStart(tokens, depths, returningIndex + 1);
            statement.Details.Add("返回列：" + Preview(Slice(sql, tokens, returningIndex + 1, returningEnd), 120));
        }

        if (verb == "REPLACE")
        {
            statement.Warnings.Add("REPLACE 在遇到主键/唯一键冲突时会先删除旧行再插入，可能触发级联删除。");
        }
    }

    private static void ExplainDdl(string sql, List<SqlToken> tokens, SqlExplanationStatement statement, string verb)
    {
        var objectIndex = 1;
        while (objectIndex < tokens.Count && tokens[objectIndex].IsWord &&
               tokens[objectIndex].Upper is "OR" or "REPLACE" or "TEMP" or "TEMPORARY" or "UNIQUE" or "CONCURRENTLY")
        {
            objectIndex++;
        }

        var typeWord = string.Empty;
        if (objectIndex < tokens.Count && tokens[objectIndex].IsWord)
        {
            typeWord = tokens[objectIndex].Upper;
            objectIndex++;
        }

        while (objectIndex < tokens.Count && tokens[objectIndex].IsWord &&
               tokens[objectIndex].Upper is "IF" or "NOT" or "EXISTS")
        {
            objectIndex++;
        }

        var (name, _) = ReadQualified(tokens, objectIndex);
        statement.Kind = verb;
        statement.Summary = $"{verb} {typeWord} {name}。".Replace("  ", " ", StringComparison.Ordinal).Trim();
        statement.Details.Add("对象：" + (name.Length > 0 ? name : "未知对象") +
                              (typeWord.Length > 0 ? $"（{typeWord}）" : string.Empty));
        statement.Details.Add("语句预览：" + Preview(sql, 200));

        if (typeWord == "INDEX")
        {
            var onIndex = FindTop(tokens, ComputeDepths(tokens), "ON");
            if (onIndex >= 0)
            {
                var (indexTable, _) = ReadQualified(tokens, onIndex + 1);
                statement.Details.Add("索引表：" + indexTable);
            }
        }

        switch (verb)
        {
            case "DROP":
                statement.Warnings.Add("DROP 会永久删除对象及其数据，执行前请备份。");
                break;
            case "ALTER":
                statement.Warnings.Add("ALTER 会修改现有对象结构，建议在低峰期执行并先备份。");
                break;
            default:
                statement.Details.Add("CREATE 只新增对象，不会修改已有数据。");
                break;
        }
    }

    private static void ExplainWith(string sql, List<SqlToken> tokens, SqlExplanationStatement statement)
    {
        var depths = ComputeDepths(tokens);
        var ctes = new List<(string Name, int Start, int End)>();
        var i = 1;
        if (i < tokens.Count && tokens[i].Is("RECURSIVE"))
        {
            statement.Details.Add("递归 CTE：WITH RECURSIVE。");
            i++;
        }

        while (i < tokens.Count && tokens[i].IsWord)
        {
            var name = tokens[i].Text;
            i++;
            if (i < tokens.Count && tokens[i].IsSymbol("("))
            {
                var columnClose = FindMatchingParen(tokens, depths, i);
                i = columnClose >= 0 ? columnClose + 1 : tokens.Count;
            }

            if (i >= tokens.Count || !tokens[i].Is("AS"))
            {
                break;
            }

            i++;
            if (i < tokens.Count && tokens[i].Is("NOT"))
            {
                i++;
            }

            if (i < tokens.Count && tokens[i].Is("MATERIALIZED"))
            {
                i++;
            }

            if (i >= tokens.Count || !tokens[i].IsSymbol("("))
            {
                break;
            }

            var bodyClose = FindMatchingParen(tokens, depths, i);
            if (bodyClose < 0)
            {
                statement.Warnings.Add($"CTE {name} 的括号不匹配，语句可能不完整。");
                break;
            }

            ctes.Add((name, i + 1, bodyClose));
            i = bodyClose + 1;
            if (i < tokens.Count && tokens[i].IsSymbol(","))
            {
                i++;
                continue;
            }

            break;
        }

        var mainKind = i < tokens.Count && tokens[i].IsWord ? tokens[i].Upper : "SELECT";
        statement.Kind = "WITH " + mainKind;
        statement.Summary = ctes.Count == 0
            ? "WITH 语句，但未能识别出 CTE 定义。"
            : $"先定义 {ctes.Count} 个 CTE（{string.Join("、", ctes.Select(c => c.Name))}），再执行 {mainKind}。";

        foreach (var cte in ctes)
        {
            var bodyTokens = tokens.GetRange(cte.Start, cte.End - cte.Start);
            statement.Details.Add($"CTE {cte.Name}：" + Preview(Slice(sql, tokens, cte.Start, cte.End), 120));

            if (bodyTokens.Any(t => t.IsWord && string.Equals(t.Text, cte.Name, StringComparison.OrdinalIgnoreCase)))
            {
                statement.Details.Add($"CTE {cte.Name} 引用了自身，可能是递归查询。");
            }

            if (bodyTokens.Any(t => t.IsSymbol("*")))
            {
                statement.Warnings.Add($"CTE {cte.Name} 使用 SELECT *，建议只取需要的列。");
            }
        }

        if (i < tokens.Count)
        {
            statement.Details.Add("主查询：" + Preview(Slice(sql, tokens, i, tokens.Count), 160));
        }

        if (ctes.Count == 0)
        {
            statement.Warnings.Add("未能解析 WITH 子句，请检查 AS ( ... ) 结构。");
        }
    }

    private static int[] ComputeDepths(IReadOnlyList<SqlToken> tokens)
    {
        var depths = new int[tokens.Count];
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsSymbol(")"))
            {
                depth = Math.Max(0, depth - 1);
            }

            depths[i] = depth;

            if (token.IsSymbol("("))
            {
                depth++;
            }
        }

        return depths;
    }

    private static int FindTop(IReadOnlyList<SqlToken> tokens, int[] depths, string word, int start = 0)
    {
        for (var i = Math.Max(0, start); i < tokens.Count; i++)
        {
            if (depths[i] == 0 && tokens[i].Is(word))
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindFirstTop(IReadOnlyList<SqlToken> tokens, int[] depths, int start, params string[] words)
    {
        for (var i = Math.Max(0, start); i < tokens.Count; i++)
        {
            if (depths[i] != 0)
            {
                continue;
            }

            foreach (var word in words)
            {
                if (tokens[i].Is(word))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int NextClauseStart(IReadOnlyList<SqlToken> tokens, int[] depths, int start)
    {
        for (var i = Math.Max(0, start); i < tokens.Count; i++)
        {
            if (depths[i] == 0 && tokens[i].IsWord && ClauseBoundaries.Contains(tokens[i].Upper))
            {
                return i;
            }
        }

        return tokens.Count;
    }

    private static int FindMatchingParen(IReadOnlyList<SqlToken> tokens, int[] depths, int openIndex)
    {
        if (openIndex < 0 || openIndex >= tokens.Count || !tokens[openIndex].IsSymbol("("))
        {
            return -1;
        }

        var depth = depths[openIndex];
        for (var i = openIndex + 1; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol(")") && depths[i] == depth)
            {
                return i;
            }
        }

        return -1;
    }

    private static List<(int Start, int End)> SplitTopLevel(IReadOnlyList<SqlToken> tokens, int[] depths, int start, int end)
    {
        var result = new List<(int Start, int End)>();
        var limit = Math.Min(end, tokens.Count);
        if (start >= limit)
        {
            return result;
        }

        var baseDepth = depths[start];
        var itemStart = start;
        for (var i = start; i < limit; i++)
        {
            if (depths[i] == baseDepth && tokens[i].IsSymbol(","))
            {
                result.Add((itemStart, i));
                itemStart = i + 1;
            }
        }

        if (itemStart < limit)
        {
            result.Add((itemStart, limit));
        }

        return result;
    }

    private static int SkipTopClause(IReadOnlyList<SqlToken> tokens, int[] depths, int index)
    {
        if (index >= tokens.Count || !tokens[index].Is("TOP"))
        {
            return index;
        }

        index++;
        if (index < tokens.Count && tokens[index].Kind == SqlTokenKind.Number)
        {
            return index + 1;
        }

        if (index < tokens.Count && tokens[index].IsSymbol("("))
        {
            var close = FindMatchingParen(tokens, depths, index);
            return close >= 0 ? close + 1 : index;
        }

        return index;
    }

    private static readonly HashSet<string> NonAliasWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ON", "USING", "JOIN", "WITH", "TABLESAMPLE", "WHERE", "GROUP", "ORDER", "LIMIT", "OFFSET",
        "HAVING", "UNION", "EXCEPT", "INTERSECT", "RETURNING", "SET", "VALUES", "WINDOW", "FOR",
    };

    private static (string Table, string? Alias) ParseTableRef(string raw)
    {
        var tokens = SqlTokenizer.Tokenize(raw).Where(t => !t.IsTrivia).ToList();
        if (tokens.Count == 0)
        {
            return (string.Empty, null);
        }

        var (name, next) = ReadQualified(tokens, 0);
        if (name.Length == 0)
        {
            return (Preview(raw, 60), null);
        }

        if (next < tokens.Count && tokens[next].Is("AS"))
        {
            next++;
        }

        string? alias = null;
        if (next < tokens.Count && IsNameToken(tokens[next]))
        {
            var candidate = tokens[next].Text;
            if (!NonAliasWords.Contains(candidate) &&
                !candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                alias = candidate;
            }
        }

        return (name, alias);
    }

    private static (string Name, int Next) ReadQualified(IReadOnlyList<SqlToken> tokens, int index)
    {
        if (index < 0 || index >= tokens.Count || !IsNameToken(tokens[index]))
        {
            return (string.Empty, index);
        }

        var parts = new List<string> { tokens[index].Text };
        var next = index + 1;
        while (next + 1 < tokens.Count && tokens[next].IsSymbol(".") && IsNameToken(tokens[next + 1]))
        {
            parts.Add(tokens[next + 1].Text);
            next += 2;
        }

        return (string.Join(".", parts), next);
    }

    private static bool IsNameToken(SqlToken token) =>
        token.IsWord || token.Kind == SqlTokenKind.Quoted;

    private static string Slice(string sql, IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        if (tokens.Count == 0 || start < 0 || start >= end || start >= tokens.Count)
        {
            return string.Empty;
        }

        var last = Math.Min(end, tokens.Count) - 1;
        var from = Math.Clamp(tokens[start].Start, 0, sql.Length);
        var to = Math.Clamp(tokens[last].End, from, sql.Length);
        return sql[from..to].Trim();
    }

    private static string Preview(string text, int maxLength)
    {
        var compact = string.Join(" ", text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        return compact[..Math.Max(0, maxLength - 1)].TrimEnd() + "…";
    }

    private static string OrUnknown(string name) => string.IsNullOrWhiteSpace(name) ? "目标表" : name;

    /// <summary>
    /// Builds the provider specific plan statement for the first statement in <paramref name="sql"/>.
    /// The returned text is meant to be reviewed/copied or run manually: for SQL Server it contains
    /// SHOWPLAN batches (GO separators) and <paramref name="analyze"/> is only honoured where the
    /// engine can actually execute the statement (PostgreSQL EXPLAIN ANALYZE).
    /// </summary>
    public static string BuildPlanSql(string? sql, DbProvider provider, bool analyze = false)
    {
        var statement = FirstStatement(sql);
        if (statement.Length == 0)
        {
            return string.Empty;
        }

        switch (provider.Kind)
        {
            case DbProviderKind.Sqlite:
                return "EXPLAIN QUERY PLAN " + statement + ";";
            case DbProviderKind.SqlServer:
                return "SET SHOWPLAN_TEXT ON;\r\nGO\r\n" + statement + ";\r\nGO\r\nSET SHOWPLAN_TEXT OFF;\r\nGO";
            case DbProviderKind.MySql:
                return "EXPLAIN FORMAT=JSON " + statement + ";";
            default:
                return (analyze ? "EXPLAIN (ANALYZE true, VERBOSE true, BUFFERS true, FORMAT TEXT)\r\n" : "EXPLAIN (VERBOSE true)\r\n")
                       + statement + ";";
        }
    }

    /// <summary>Human readable note shown next to the generated plan statement.</summary>
    public static string DescribePlanSupport(DbProvider provider, bool analyze)
    {
        switch (provider.Kind)
        {
            case DbProviderKind.Sqlite:
                return "SQLite 使用 EXPLAIN QUERY PLAN，只显示访问路径，不会执行语句。";
            case DbProviderKind.SqlServer:
                return "SQL Server 需要先 SET SHOWPLAN_TEXT ON，再执行语句；脚本含 GO 批次分隔符，可在 SSMS 中运行。";
            case DbProviderKind.MySql:
                return "MySQL 使用 EXPLAIN FORMAT=JSON，只支持 SELECT / INSERT / UPDATE / DELETE / REPLACE。";
            default:
                return analyze
                    ? "EXPLAIN ANALYZE 会真正执行语句并返回实际耗时，请只对 SELECT 使用。"
                    : "PostgreSQL 使用 EXPLAIN (VERBOSE)，不会执行语句；需要真实耗时可改用 ANALYZE。";
        }
    }

    /// <summary>True when the provider can show a plan without executing the statement.</summary>
    public static bool CanPlanWithoutExecuting(DbProvider provider) =>
        provider.Kind is DbProviderKind.Sqlite or DbProviderKind.SqlServer or DbProviderKind.PostgreSql;
}

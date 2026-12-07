namespace DbViewer.Core;

/// <summary>
/// v4.42.5 只读保护：判断一段脚本里有没有写操作。
/// SQLite 靠连接串 <c>Mode=ReadOnly</c> 做物理保护；SQL Server / MySQL / PostgreSQL
/// 没法在只读连接上强制，就在界面层用这个类把写语句拦下来。
/// </summary>
public static class SqlGuard
{
    /// <summary>会改数据或改结构的语句首词。</summary>
    private static readonly HashSet<string> WriteWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "REPLACE", "UPSERT",
        "CREATE", "ALTER", "DROP", "TRUNCATE", "RENAME",
        "ATTACH", "DETACH", "VACUUM", "REINDEX",
        "GRANT", "REVOKE", "COPY", "CALL", "EXEC", "EXECUTE",
        "LOCK", "FLUSH", "OPTIMIZE", "ANALYZE", "IMPORT", "LOAD",
    };

    /// <summary>
    /// 返回脚本里第一条写语句的首词（例如 "UPDATE"）；整段都是读语句时返回 <c>null</c>。
    /// 按分号切句、只看每句的首词，所以字符串和注释里出现的 UPDATE 不会误报。
    /// </summary>
    public static string? FindWriteStatement(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return null;
        }

        var tokens = SqlTokenizer.Tokenize(sql);
        var statement = new List<SqlToken>();

        foreach (var token in tokens)
        {
            if (token.IsSymbol(";"))
            {
                var hit = Inspect(statement);
                if (hit is not null)
                {
                    return hit;
                }

                statement.Clear();
                continue;
            }

            statement.Add(token);
        }

        return Inspect(statement);
    }

    private static string? Inspect(List<SqlToken> tokens)
    {
        var words = new List<string>();
        foreach (var token in tokens)
        {
            if (token.IsWord)
            {
                words.Add(token.Upper);
            }
        }

        if (words.Count == 0)
        {
            return null;
        }

        // 跳过 EXPLAIN [ANALYZE] [(...)] 之类的修饰，看真正的主语句
        var i = 0;
        while (i < words.Count && words[i] == "EXPLAIN") i++;
        while (i < words.Count && words[i] is "ANALYZE" or "VERBOSE" or "QUERY" or "PLAN" or "FORMAT" or "JSON" or "TREE" or "TEXT" or "EXTENDED") i++;

        if (i >= words.Count)
        {
            return null;
        }

        var first = words[i];

        // WITH ... UPDATE / DELETE / INSERT：CTE 之后的那个主语句也可能是写
        if (first == "WITH")
        {
            foreach (var word in words)
            {
                if (word is "UPDATE" or "DELETE" or "INSERT" or "MERGE")
                {
                    return word;
                }
            }

            return null;
        }

        return WriteWords.Contains(first) ? first : null;
    }
}

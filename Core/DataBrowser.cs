namespace DbViewer.Core;

/// <summary>Builds the SELECT statements used by the table data browser (server paging, sorting, filters).</summary>
public static class DataBrowser
{
    public static string? BuildWhere(DbProvider provider, IReadOnlyList<ColumnInfo> columns, string? whereSql, string? keyword)
    {
        string? keywordPart = null;
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            // v4.42.5：% _ 必须转义，否则搜 50% 会匹配全部行、搜 a_b 会匹配 axb；
            // SQL Server 的字面量要带 N 前缀，不然中文在非中文排序规则的库上永远搜不到。
            var literal = provider.LikeLiteral(keyword.Trim());
            var escape = provider.LikeEscapeClause;
            var searchable = columns
                .Where(c => !c.IsBinary)
                .Select(c => provider.CastAsText(provider.Quote(c.Name)))
                .ToList();

            if (searchable.Count > 0)
            {
                keywordPart = "(" + string.Join(" OR ",
                    searchable.Select(c => $"{c} {provider.LikeOperator} {literal}{escape}")) + ")";
            }
        }

        var hasWhere = !string.IsNullOrWhiteSpace(whereSql);
        if (hasWhere && keywordPart is not null)
        {
            return "(" + whereSql!.Trim() + ") AND " + keywordPart;
        }

        if (hasWhere)
        {
            return "(" + whereSql!.Trim() + ")";
        }

        return keywordPart;
    }

    public static string? BuildOrderBy(DbProvider provider, TableDetails details, string? sortColumn, bool sortDescending)
    {
        if (!string.IsNullOrWhiteSpace(sortColumn) &&
            details.Columns.Any(c => string.Equals(c.Name, sortColumn, StringComparison.OrdinalIgnoreCase)))
        {
            return provider.Quote(sortColumn) + (sortDescending ? " DESC" : " ASC");
        }

        var pk = details.PrimaryKeyColumns;
        var pkOrder = string.Join(", ", pk.Select(c => provider.Quote(c.Name)));

        // v4.42.5：排序键后补主键做 tie-breaker，否则排序值重复时跨页会漂移
        if (!string.IsNullOrWhiteSpace(sortColumn))
        {
            var dir = sortDescending ? " DESC" : " ASC";
            return pkOrder.Length == 0
                ? provider.Quote(sortColumn) + dir
                : provider.Quote(sortColumn) + dir + ", " + pkOrder;
        }

        if (pk.Count > 0)
        {
            return pkOrder;
        }

        // v4.42.5：无主键的表和视图 —— 以前返回 null，导致 LIMIT/OFFSET 没有 ORDER BY，
        // 翻页会重复行、漏行。这里按列序排一个确定顺序兜底。
        var stable = details.Columns
            .Where(c => !c.IsBinary)
            .OrderBy(c => c.Ordinal)
            .Select(c => provider.Quote(c.Name))
            .ToList();
        return stable.Count == 0 ? null : string.Join(", ", stable);
    }

    public static string BuildPageSql(
        DbProvider provider,
        TableDetails details,
        string? whereSql,
        string? keyword,
        string? sortColumn,
        bool sortDescending,
        long offset,
        int limit)
    {
        var where = BuildWhere(provider, details.Columns, whereSql, keyword);
        var orderBy = BuildOrderBy(provider, details, sortColumn, sortDescending);
        return provider.BuildPagedSelect("*", details.Object.QualifiedName(provider), where, orderBy, offset, limit);
    }

    public static string BuildCountSql(DbProvider provider, TableDetails details, string? whereSql, string? keyword)
    {
        var where = BuildWhere(provider, details.Columns, whereSql, keyword);
        var sql = "SELECT COUNT(*) FROM " + details.Object.QualifiedName(provider);
        return string.IsNullOrWhiteSpace(where) ? sql : sql + " WHERE " + where;
    }
}

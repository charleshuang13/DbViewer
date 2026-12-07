namespace DbViewer.Core;

/// <summary>Builds the SELECT statements used by the table data browser (server paging, sorting, filters).</summary>
public static class DataBrowser
{
    public static string? BuildWhere(DbProvider provider, IReadOnlyList<ColumnInfo> columns, string? whereSql, string? keyword)
    {
        string? keywordPart = null;
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var literal = "%" + keyword.Trim().Replace("'", "''") + "%";
            var searchable = columns
                .Where(c => !c.IsBinary)
                .Select(c => provider.CastAsText(provider.Quote(c.Name)))
                .ToList();

            if (searchable.Count > 0)
            {
                keywordPart = "(" + string.Join(" OR ", searchable.Select(c => $"{c} {provider.LikeOperator} '{literal}'")) + ")";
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
        if (pk.Count > 0)
        {
            return string.Join(", ", pk.Select(c => provider.Quote(c.Name)));
        }

        return null;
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

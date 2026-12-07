using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace DbViewer.Core;

/// <summary>Supported database engines.</summary>
public enum DbProviderKind
{
    Sqlite = 0,
    SqlServer = 1,
    MySql = 2,
    PostgreSql = 3,
}

/// <summary>
/// Thin abstraction over ADO.NET providers so the rest of the app can stay provider agnostic:
/// identifier quoting, paging syntax, literal formatting and connection creation live here.
/// </summary>
public sealed class DbProvider
{
    private readonly Func<string, DbConnection> _factory;

    public DbProvider(DbProviderKind kind, string displayName, string sampleConnectionString, int defaultPort, Func<string, DbConnection> factory)
    {
        Kind = kind;
        DisplayName = displayName;
        SampleConnectionString = sampleConnectionString;
        DefaultPort = defaultPort;
        _factory = factory;
    }

    public DbProviderKind Kind { get; }
    public string DisplayName { get; }
    public string SampleConnectionString { get; }
    public int DefaultPort { get; }
    public bool IsFileBased => Kind == DbProviderKind.Sqlite;
    public bool SupportsSchemas => Kind is DbProviderKind.SqlServer or DbProviderKind.PostgreSql;
    public string LikeOperator => Kind == DbProviderKind.PostgreSql ? "ILIKE" : "LIKE";

    public DbConnection CreateConnection(string connectionString) => _factory(connectionString);

    public override string ToString() => DisplayName;

    public string Quote(string identifier)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return identifier;
        }

        return Kind switch
        {
            DbProviderKind.SqlServer => "[" + identifier.Replace("]", "]]") + "]",
            DbProviderKind.MySql => "`" + identifier.Replace("`", "``") + "`",
            _ => "\"" + identifier.Replace("\"", "\"\"") + "\"",
        };
    }

    public string Qualify(string? schema, string name) =>
        string.IsNullOrWhiteSpace(schema) ? Quote(name) : Quote(schema) + "." + Quote(name);

    public string CastAsText(string quotedExpression) => Kind switch
    {
        DbProviderKind.Sqlite => $"CAST({quotedExpression} AS TEXT)",
        DbProviderKind.SqlServer => $"CAST({quotedExpression} AS NVARCHAR(MAX))",
        DbProviderKind.MySql => $"CAST({quotedExpression} AS CHAR)",
        _ => $"CAST({quotedExpression} AS TEXT)",
    };

    /// <summary>Builds a provider specific paged SELECT statement (offset/limit values are app controlled integers).</summary>
    public string BuildPagedSelect(string selectList, string fromClause, string? whereClause, string? orderByClause, long offset, int limit)
    {
        var sb = new StringBuilder();
        sb.Append("SELECT ").Append(selectList).Append(" FROM ").Append(fromClause);
        if (!string.IsNullOrWhiteSpace(whereClause))
        {
            sb.Append(" WHERE ").Append(whereClause);
        }

        if (Kind == DbProviderKind.SqlServer)
        {
            sb.Append(" ORDER BY ").Append(string.IsNullOrWhiteSpace(orderByClause) ? "(SELECT NULL)" : orderByClause);
            sb.Append(" OFFSET ").Append(offset).Append(" ROWS FETCH NEXT ").Append(limit).Append(" ROWS ONLY");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(orderByClause))
            {
                sb.Append(" ORDER BY ").Append(orderByClause);
            }

            sb.Append(" LIMIT ").Append(limit).Append(" OFFSET ").Append(offset);
        }

        return sb.ToString();
    }

    /// <summary>
    /// v4.42.5：LIKE 的转义字符。MySQL 用 |（反斜杠在 MySQL 字符串里还有一层转义，双重转义太容易错），其余方言用反斜杠。
    /// </summary>
    public char LikeEscapeChar => Kind == DbProviderKind.MySql ? '|' : '\\';

    /// <summary>把用户输入转成 LIKE 的 pattern 片段（转义 % _ 与转义符本身；MySQL 额外转义反斜杠）。</summary>
    public string LikePattern(string? text)
    {
        var esc = LikeEscapeChar;
        var sb = new StringBuilder();
        foreach (var ch in text ?? string.Empty)
        {
            if (ch == '%' || ch == '_' || ch == esc)
            {
                sb.Append(esc).Append(ch);
                continue;
            }

            if (ch == '\'')
            {
                sb.Append("''");
                continue;
            }

            if (ch == '\\' && Kind == DbProviderKind.MySql)
            {
                sb.Append("\\\\");
                continue;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    /// <summary>LIKE 用的完整字面量（含首尾 %，SQL Server 补 N 前缀，否则中文排序规则下搜不到）。</summary>
    public string LikeLiteral(string? text)
    {
        var prefix = Kind == DbProviderKind.SqlServer ? "N" : string.Empty;
        return prefix + "'%" + LikePattern(text) + "%'";
    }

    /// <summary>LIKE 表达式后面必须跟的 ESCAPE 子句，否则上面的 % _ 转义不生效。</summary>
    public string LikeEscapeClause => Kind == DbProviderKind.MySql ? " ESCAPE '|'" : " ESCAPE '\\'";

    /// <summary>
    /// 字符串字面量转义：单引号双写；MySQL 还要转义反斜杠（默认 sql_mode 下它是转义符，
    /// 不处理会让 'C:\temp' 入库变成 'C:temp'）。
    /// </summary>
    private string EscapeText(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var ch in text)
        {
            if (ch == '\'')
            {
                sb.Append("''");
            }
            else if (ch == '\\' && Kind == DbProviderKind.MySql)
            {
                sb.Append("\\\\");
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    /// <summary>Formats a CLR value as a SQL literal (used by the "export as INSERT" feature).</summary>
    public string SqlLiteral(object? value)
    {
        if (value is null || value is DBNull)
        {
            return "NULL";
        }

        switch (value)
        {
            case string s:
                // SQL Server 需要 N 前缀，否则中文按 varchar 编码（库排序规则不是中文时变成 ??）
                return (Kind == DbProviderKind.SqlServer ? "N'" : "'") + EscapeText(s) + "'";
            case char c:
                return (Kind == DbProviderKind.SqlServer ? "N'" : "'") + EscapeText(c.ToString()) + "'";
            case bool b:
                return Kind == DbProviderKind.PostgreSql ? (b ? "TRUE" : "FALSE") : (b ? "1" : "0");
            case byte[] bytes:
                return Kind switch
                {
                    DbProviderKind.Sqlite => "X'" + Convert.ToHexString(bytes) + "'",
                    DbProviderKind.PostgreSql => "'\\x" + Convert.ToHexString(bytes) + "'",
                    _ => "0x" + Convert.ToHexString(bytes),
                };
            case DateTime dt:
                // MySQL DATETIME 最多 6 位小数，7 位在 strict 模式下直接报错
                return "'" + dt.ToString(
                    Kind == DbProviderKind.MySql ? "yyyy-MM-dd HH:mm:ss.ffffff" : "yyyy-MM-dd HH:mm:ss.fffffff",
                    CultureInfo.InvariantCulture) + "'";
            case DateTimeOffset dto:
                // MySQL 的时间字面量不接受 +08:00 偏移
                return Kind == DbProviderKind.MySql
                    ? "'" + dto.DateTime.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "'"
                    : "'" + dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture) + "'";
            case TimeSpan ts:
                // PostgreSQL 的 interval 必须带 INTERVAL 关键字
                return Kind == DbProviderKind.PostgreSql
                    ? "INTERVAL '" + ts.ToString("c", CultureInfo.InvariantCulture) + "'"
                    : "'" + ts.ToString("c", CultureInfo.InvariantCulture) + "'";
            case Guid g:
                return "'" + g.ToString() + "'";
            case float f:
                return float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : "NULL";
            case double d:
                return double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "NULL";
            case decimal m:
                return m.ToString(CultureInfo.InvariantCulture);
            case IFormattable formattable when value is not Enum:
                return formattable.ToString(null, CultureInfo.InvariantCulture) ?? "NULL";
            default:
                return "'" + EscapeText(value.ToString() ?? string.Empty) + "'";
        }
    }
}

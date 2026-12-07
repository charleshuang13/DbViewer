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
                return "'" + s.Replace("'", "''") + "'";
            case char c:
                return "'" + c.ToString().Replace("'", "''") + "'";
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
                return "'" + dt.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "'";
            case DateTimeOffset dto:
                return "'" + dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture) + "'";
            case TimeSpan ts:
                return "'" + ts.ToString() + "'";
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
                return "'" + (value.ToString() ?? string.Empty).Replace("'", "''") + "'";
        }
    }
}

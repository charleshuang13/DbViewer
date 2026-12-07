using System.Data.Common;
using System.Globalization;

namespace DbViewer.Core;

/// <summary>Reads metadata (tables, views, columns, indexes, foreign keys) for the active provider.</summary>
public sealed partial class SchemaService
{
    private readonly DbProvider _provider;

    public SchemaService(DbProvider provider) => _provider = provider;

    public DbProvider Provider => _provider;

    public Task<List<DbObjectInfo>> GetObjectsAsync(DbConnection connection, CancellationToken ct = default) => _provider.Kind switch
    {
        DbProviderKind.Sqlite => GetSqliteObjectsAsync(connection, ct),
        DbProviderKind.SqlServer => GetSqlServerObjectsAsync(connection, ct),
        DbProviderKind.MySql => GetMySqlObjectsAsync(connection, ct),
        _ => GetPostgresObjectsAsync(connection, ct),
    };

    public Task<TableDetails> GetTableDetailsAsync(DbConnection connection, DbObjectInfo obj, CancellationToken ct = default) => _provider.Kind switch
    {
        DbProviderKind.Sqlite => GetSqliteDetailsAsync(connection, obj, ct),
        DbProviderKind.SqlServer => GetSqlServerDetailsAsync(connection, obj, ct),
        DbProviderKind.MySql => GetMySqlDetailsAsync(connection, obj, ct),
        _ => GetPostgresDetailsAsync(connection, obj, ct),
    };

    public async Task<long> CountRowsAsync(DbConnection connection, string qualifiedTable, string? where, CancellationToken ct = default)
    {
        var sql = "SELECT COUNT(*) FROM " + qualifiedTable;
        if (!string.IsNullOrWhiteSpace(where))
        {
            sql += " WHERE " + where;
        }

        using var cmd = CreateCommand(connection, sql);
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Returns the provider's own DDL when it can be retrieved cheaply (SQLite / MySQL).</summary>
    public async Task<string?> TryGetNativeDdlAsync(DbConnection connection, TableDetails details, CancellationToken ct = default)
    {
        try
        {
            switch (_provider.Kind)
            {
                case DbProviderKind.Sqlite:
                    using (var cmd = CreateCommand(connection, "SELECT sql FROM sqlite_master WHERE name = @n"))
                    {
                        AddParam(cmd, "@n", details.Object.Name);
                        return await cmd.ExecuteScalarAsync(ct) as string;
                    }

                case DbProviderKind.MySql:
                    using (var cmd = CreateCommand(connection, "SHOW CREATE TABLE " + details.Object.QualifiedName(_provider)))
                    using (var reader = await cmd.ExecuteReaderAsync(ct))
                    {
                        if (await reader.ReadAsync(ct) && reader.FieldCount > 1)
                        {
                            return reader.GetValue(1) as string;
                        }
                    }

                    return null;

                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    private async Task<List<DbObjectInfo>> GetSqliteObjectsAsync(DbConnection connection, CancellationToken ct)
    {
        var list = new List<DbObjectInfo>();
        using var cmd = CreateCommand(connection,
            "SELECT name, type FROM sqlite_master WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' ORDER BY type, name");
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new DbObjectInfo
            {
                Name = reader.GetString(0),
                IsView = !string.Equals(reader.GetString(1), "table", StringComparison.OrdinalIgnoreCase),
            });
        }

        return list;
    }

    private async Task<TableDetails> GetSqliteDetailsAsync(DbConnection connection, DbObjectInfo obj, CancellationToken ct)
    {
        var details = new TableDetails(obj);
        var tableLiteral = obj.Name.Replace("'", "''");

        // v4.42.5：table_xinfo 比 table_info 多一个 hidden 列，用来识别生成列（hidden = 2 虚拟 / 3 存储）
        using (var cmd = CreateCommand(connection, $"PRAGMA table_xinfo('{tableLiteral}')"))
        using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                details.Columns.Add(new ColumnInfo
                {
                    Name = reader.GetString(reader.GetOrdinal("name")),
                    DataType = reader.IsDBNull(reader.GetOrdinal("type")) ? string.Empty : reader.GetString(reader.GetOrdinal("type")),
                    IsNullable = Int32(reader, "notnull") == 0,
                    IsPrimaryKey = Int32(reader, "pk") > 0,
                    Ordinal = Int32(reader, "cid"),
                    DefaultValue = Text(reader, "dflt_value"),
                    IsComputed = Int32(reader, "hidden") > 1,
                });
            }
        }

        var indexes = new List<(string Name, bool Unique, bool Primary)>();
        using (var cmd = CreateCommand(connection, $"PRAGMA index_list('{tableLiteral}')"))
        using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(reader.GetOrdinal("name"));
                if (name.StartsWith("sqlite_autoindex", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var origin = Text(reader, "origin") ?? string.Empty;
                indexes.Add((name, Int32(reader, "unique") != 0, origin.Equals("pk", StringComparison.OrdinalIgnoreCase)));
            }
        }

        foreach (var (name, unique, primary) in indexes)
        {
            var index = new IndexInfo { Name = name, IsUnique = unique, IsPrimary = primary };
            using var cmd = CreateCommand(connection, $"PRAGMA index_info('{name.Replace("'", "''")}')");
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var column = Text(reader, "name");
                if (column is not null)
                {
                    index.Columns.Add(column);
                }
            }

            details.Indexes.Add(index);
        }

        var pending = new Dictionary<int, ForeignKeyInfo>();
        using (var cmd = CreateCommand(connection, $"PRAGMA foreign_key_list('{tableLiteral}')"))
        using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var id = Int32(reader, "id");
                if (!pending.TryGetValue(id, out var fk))
                {
                    fk = new ForeignKeyInfo
                    {
                        Name = "FK_" + reader.GetString(reader.GetOrdinal("table")) + "_" + id,
                        ReferencedTable = reader.GetString(reader.GetOrdinal("table")),
                    };
                    pending[id] = fk;
                    details.ForeignKeys.Add(fk);
                }

                var from = Text(reader, "from");
                if (from is not null)
                {
                    fk.Columns.Add(from);
                }

                var to = Text(reader, "to");
                if (to is not null)
                {
                    fk.ReferencedColumns.Add(to);
                }
            }
        }

        return details;
    }

    internal static DbCommand CreateCommand(DbConnection connection, string sql)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 120;
        return cmd;
    }

    internal static void AddParam(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    internal static int Int32(DbDataReader reader, string column) =>
        Convert.ToInt32(reader.GetValue(reader.GetOrdinal(column)), CultureInfo.InvariantCulture);

    internal static bool Bool(DbDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal))
        {
            return false;
        }

        var value = reader.GetValue(ordinal);
        return value switch
        {
            bool b => b,
            string s => s.Equals("YES", StringComparison.OrdinalIgnoreCase) || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
            _ => Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0,
        };
    }

    internal static string? Text(DbDataReader reader, string column) =>
        reader.IsDBNull(reader.GetOrdinal(column))
            ? null
            : Convert.ToString(reader.GetValue(reader.GetOrdinal(column)), CultureInfo.InvariantCulture);
}

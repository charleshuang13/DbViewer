using System.Data.Common;

namespace DbViewer.Core;

public sealed partial class SchemaService
{
    private async Task<List<DbObjectInfo>> GetMySqlObjectsAsync(DbConnection connection, CancellationToken ct)
    {
        var list = new List<DbObjectInfo>();
        using var cmd = CreateCommand(connection, """
            SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE
            FROM information_schema.TABLES
            WHERE TABLE_SCHEMA = DATABASE()
            ORDER BY CASE WHEN TABLE_TYPE = 'BASE TABLE' THEN 0 ELSE 1 END, TABLE_NAME
            """);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new DbObjectInfo
            {
                Schema = Text(reader, "TABLE_SCHEMA") ?? string.Empty,
                Name = reader.GetString(reader.GetOrdinal("TABLE_NAME")),
                IsView = !string.Equals(Text(reader, "TABLE_TYPE"), "BASE TABLE", StringComparison.OrdinalIgnoreCase),
            });
        }

        return list;
    }

    private async Task<TableDetails> GetMySqlDetailsAsync(DbConnection connection, DbObjectInfo obj, CancellationToken ct)
    {
        var details = new TableDetails(obj);

        using (var cmd = CreateCommand(connection, """
            SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_KEY, ORDINAL_POSITION, COLUMN_DEFAULT, EXTRA
            FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t
            ORDER BY ORDINAL_POSITION
            """))
        {
            AddParam(cmd, "@t", obj.Name);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                details.Columns.Add(new ColumnInfo
                {
                    Name = reader.GetString(0),
                    DataType = reader.GetString(1),
                    IsNullable = string.Equals(Text(reader, "IS_NULLABLE"), "YES", StringComparison.OrdinalIgnoreCase),
                    IsPrimaryKey = string.Equals(Text(reader, "COLUMN_KEY"), "PRI", StringComparison.OrdinalIgnoreCase),
                    Ordinal = Int32(reader, "ORDINAL_POSITION"),
                    DefaultValue = Text(reader, "COLUMN_DEFAULT"),
                    // v4.42.5：GENERATED ALWAYS AS (...) 的列不能写
                    IsComputed = (Text(reader, "EXTRA") ?? string.Empty).Contains("GENERATED", StringComparison.OrdinalIgnoreCase),
                });
            }
        }

        using (var cmd = CreateCommand(connection, """
            SELECT INDEX_NAME, NON_UNIQUE, SEQ_IN_INDEX, COLUMN_NAME
            FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t
            ORDER BY INDEX_NAME, SEQ_IN_INDEX
            """))
        {
            AddParam(cmd, "@t", obj.Name);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            IndexInfo? current = null;
            var currentName = string.Empty;
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (current is null || !string.Equals(name, currentName, StringComparison.Ordinal))
                {
                    current = new IndexInfo
                    {
                        Name = name,
                        IsUnique = Int32(reader, "NON_UNIQUE") == 0,
                        IsPrimary = string.Equals(name, "PRIMARY", StringComparison.OrdinalIgnoreCase),
                    };
                    currentName = name;
                    details.Indexes.Add(current);
                }

                var column = Text(reader, "COLUMN_NAME");
                if (!string.IsNullOrEmpty(column))
                {
                    current.Columns.Add(column);
                }
            }
        }

        using (var cmd = CreateCommand(connection, """
            SELECT CONSTRAINT_NAME, COLUMN_NAME, REFERENCED_TABLE_SCHEMA, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME
            FROM information_schema.KEY_COLUMN_USAGE
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t AND REFERENCED_TABLE_NAME IS NOT NULL
            ORDER BY CONSTRAINT_NAME, ORDINAL_POSITION
            """))
        {
            AddParam(cmd, "@t", obj.Name);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            ForeignKeyInfo? current = null;
            var currentName = string.Empty;
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (current is null || !string.Equals(name, currentName, StringComparison.Ordinal))
                {
                    current = new ForeignKeyInfo
                    {
                        Name = name,
                        ReferencedSchema = Text(reader, "REFERENCED_TABLE_SCHEMA") ?? string.Empty,
                        ReferencedTable = Text(reader, "REFERENCED_TABLE_NAME") ?? string.Empty,
                    };
                    currentName = name;
                    details.ForeignKeys.Add(current);
                }

                current.Columns.Add(reader.GetString(1));
                var referenced = Text(reader, "REFERENCED_COLUMN_NAME");
                if (referenced is not null)
                {
                    current.ReferencedColumns.Add(referenced);
                }
            }
        }

        return details;
    }
}

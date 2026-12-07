using System.Data.Common;
using System.Globalization;

namespace DbViewer.Core;

public sealed partial class SchemaService
{
    private async Task<List<DbObjectInfo>> GetSqlServerObjectsAsync(DbConnection connection, CancellationToken ct)
    {
        var list = new List<DbObjectInfo>();
        using var cmd = CreateCommand(connection, """
            SELECT s.name AS schema_name, o.name AS object_name, o.type
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
            ORDER BY CASE WHEN o.type = 'U' THEN 0 ELSE 1 END, s.name, o.name
            """);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new DbObjectInfo
            {
                Schema = reader.GetString(0),
                Name = reader.GetString(1),
                IsView = string.Equals(reader.GetString(2).Trim(), "V", StringComparison.OrdinalIgnoreCase),
            });
        }

        return list;
    }

    private async Task<TableDetails> GetSqlServerDetailsAsync(DbConnection connection, DbObjectInfo obj, CancellationToken ct)
    {
        var details = new TableDetails(obj);
        var full = obj.QualifiedName(_provider);

        using (var cmd = CreateCommand(connection, """
            SELECT c.name, t.name AS type_name, c.max_length, c.precision, c.scale, c.is_nullable, c.column_id,
                   c.is_computed,
                   CASE WHEN EXISTS (
                       SELECT 1 FROM sys.indexes i
                       JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                       WHERE i.object_id = c.object_id AND i.is_primary_key = 1 AND ic.column_id = c.column_id
                   ) THEN 1 ELSE 0 END AS is_pk,
                   dc.definition
            FROM sys.columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            LEFT JOIN sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
            WHERE c.object_id = OBJECT_ID(@full)
            ORDER BY c.column_id
            """))
        {
            AddParam(cmd, "@full", full);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                details.Columns.Add(new ColumnInfo
                {
                    Name = reader.GetString(0),
                    DataType = FormatSqlServerType(reader.GetString(1), Int32(reader, "max_length"), Int32(reader, "precision"), Int32(reader, "scale")),
                    IsNullable = Bool(reader, "is_nullable"),
                    IsPrimaryKey = Int32(reader, "is_pk") != 0,
                    Ordinal = Int32(reader, "column_id"),
                    DefaultValue = Text(reader, "definition"),
                    // v4.42.5：计算列和 timestamp(= rowversion) 不能出现在 INSERT/UPDATE 里
                    IsComputed = Int32(reader, "is_computed") != 0
                                 || string.Equals(reader.GetString(1), "timestamp", StringComparison.OrdinalIgnoreCase),
                });
            }
        }

        using (var cmd = CreateCommand(connection, """
            SELECT i.name, i.is_unique, i.is_primary_key, c.name AS column_name, ic.key_ordinal
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.object_id = OBJECT_ID(@full) AND i.name IS NOT NULL
            ORDER BY i.name, ic.key_ordinal
            """))
        {
            AddParam(cmd, "@full", full);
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
                        IsUnique = Bool(reader, "is_unique"),
                        IsPrimary = Bool(reader, "is_primary_key"),
                    };
                    currentName = name;
                    details.Indexes.Add(current);
                }

                current.Columns.Add(reader.GetString(3));
            }
        }

        using (var cmd = CreateCommand(connection, """
            SELECT fk.name, fkc.constraint_column_id, pc.name AS parent_column,
                   OBJECT_SCHEMA_NAME(fk.referenced_object_id) AS ref_schema,
                   OBJECT_NAME(fk.referenced_object_id) AS ref_table,
                   rc.name AS ref_column
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
            JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
            JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            WHERE fk.parent_object_id = OBJECT_ID(@full)
            ORDER BY fk.name, fkc.constraint_column_id
            """))
        {
            AddParam(cmd, "@full", full);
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
                        ReferencedSchema = Text(reader, "ref_schema") ?? string.Empty,
                        ReferencedTable = Text(reader, "ref_table") ?? string.Empty,
                    };
                    currentName = name;
                    details.ForeignKeys.Add(current);
                }

                current.Columns.Add(reader.GetString(2));
                current.ReferencedColumns.Add(reader.GetString(5));
            }
        }

        return details;
    }

    private static string FormatSqlServerType(string typeName, int maxLength, int precision, int scale)
    {
        var length = maxLength < 0
            ? "max"
            : (typeName is "nvarchar" or "nchar" ? Math.Max(1, maxLength / 2) : maxLength).ToString(CultureInfo.InvariantCulture);

        return typeName switch
        {
            "varchar" or "char" or "varbinary" or "binary" or "nvarchar" or "nchar" => $"{typeName}({length})",
            "decimal" or "numeric" => $"{typeName}({precision},{scale})",
            _ => typeName,
        };
    }
}

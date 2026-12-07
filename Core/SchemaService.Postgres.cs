using System.Data.Common;

namespace DbViewer.Core;

public sealed partial class SchemaService
{
    private async Task<List<DbObjectInfo>> GetPostgresObjectsAsync(DbConnection connection, CancellationToken ct)
    {
        var list = new List<DbObjectInfo>();
        using var cmd = CreateCommand(connection, """
            SELECT table_schema, table_name, table_type
            FROM information_schema.tables
            WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
            ORDER BY CASE WHEN table_type = 'BASE TABLE' THEN 0 ELSE 1 END, table_schema, table_name
            """);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new DbObjectInfo
            {
                Schema = Text(reader, "table_schema") ?? string.Empty,
                Name = reader.GetString(reader.GetOrdinal("table_name")),
                IsView = !string.Equals(Text(reader, "table_type"), "BASE TABLE", StringComparison.OrdinalIgnoreCase),
            });
        }

        return list;
    }

    private async Task<TableDetails> GetPostgresDetailsAsync(DbConnection connection, DbObjectInfo obj, CancellationToken ct)
    {
        var details = new TableDetails(obj);

        using (var cmd = CreateCommand(connection, """
            SELECT c.column_name, c.data_type, c.is_nullable, c.ordinal_position, c.column_default,
                   c.character_maximum_length, c.numeric_precision, c.numeric_scale, c.is_generated,
                   CASE WHEN pk.column_name IS NULL THEN 0 ELSE 1 END AS is_pk
            FROM information_schema.columns c
            LEFT JOIN (
                SELECT kcu.table_schema, kcu.table_name, kcu.column_name
                FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu
                  ON kcu.constraint_name = tc.constraint_name AND kcu.constraint_schema = tc.constraint_schema
                WHERE tc.constraint_type = 'PRIMARY KEY'
            ) pk ON pk.table_schema = c.table_schema AND pk.table_name = c.table_name AND pk.column_name = c.column_name
            WHERE c.table_schema = @s AND c.table_name = @t
            ORDER BY c.ordinal_position
            """))
        {
            AddParam(cmd, "@s", obj.Schema);
            AddParam(cmd, "@t", obj.Name);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var typeName = reader.GetString(1);
                var length = reader.IsDBNull(reader.GetOrdinal("character_maximum_length"))
                    ? (int?)null
                    : Int32(reader, "character_maximum_length");
                var precision = reader.IsDBNull(reader.GetOrdinal("numeric_precision"))
                    ? (int?)null
                    : Int32(reader, "numeric_precision");
                var scale = reader.IsDBNull(reader.GetOrdinal("numeric_scale"))
                    ? (int?)null
                    : Int32(reader, "numeric_scale");

                if (length is not null && typeName is "character varying" or "character")
                {
                    typeName += $"({length})";
                }
                else if (precision is not null && typeName is "numeric" or "decimal")
                {
                    typeName += $"({precision},{scale ?? 0})";
                }

                details.Columns.Add(new ColumnInfo
                {
                    Name = reader.GetString(0),
                    DataType = typeName,
                    IsNullable = Bool(reader, "is_nullable"),
                    IsPrimaryKey = Int32(reader, "is_pk") != 0,
                    Ordinal = Int32(reader, "ordinal_position"),
                    DefaultValue = Text(reader, "column_default"),
                    // v4.42.5：GENERATED ALWAYS AS IDENTITY / STORED 的列不能写
                    IsComputed = string.Equals(Text(reader, "is_generated"), "ALWAYS", StringComparison.OrdinalIgnoreCase),
                });
            }
        }

        using (var cmd = CreateCommand(connection, """
            SELECT i.relname AS index_name, ix.indisunique AS is_unique, a.attname AS column_name, k.ord
            FROM pg_index ix
            JOIN pg_class i ON i.oid = ix.indexrelid
            JOIN pg_class t ON t.oid = ix.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN LATERAL unnest(ix.indkey) WITH ORDINALITY AS k(attnum, ord) ON true
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE n.nspname = @s AND t.relname = @t
            ORDER BY i.relname, k.ord
            """))
        {
            AddParam(cmd, "@s", obj.Schema);
            AddParam(cmd, "@t", obj.Name);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            IndexInfo? current = null;
            var currentName = string.Empty;
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (current is null || !string.Equals(name, currentName, StringComparison.Ordinal))
                {
                    current = new IndexInfo { Name = name, IsUnique = Bool(reader, "is_unique") };
                    currentName = name;
                    details.Indexes.Add(current);
                }

                current.Columns.Add(reader.GetString(2));
            }
        }

        using (var cmd = CreateCommand(connection, """
            SELECT con.conname, ns2.nspname AS ref_schema, cl2.relname AS ref_table,
                   a1.attname AS column_name, a2.attname AS ref_column, k.ord
            FROM pg_constraint con
            JOIN pg_class cl1 ON cl1.oid = con.conrelid
            JOIN pg_namespace ns1 ON ns1.oid = cl1.relnamespace
            JOIN pg_class cl2 ON cl2.oid = con.confrelid
            JOIN pg_namespace ns2 ON ns2.oid = cl2.relnamespace
            JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY AS k(attnum1, attnum2, ord) ON true
            JOIN pg_attribute a1 ON a1.attrelid = con.conrelid AND a1.attnum = k.attnum1
            JOIN pg_attribute a2 ON a2.attrelid = con.confrelid AND a2.attnum = k.attnum2
            WHERE con.contype = 'f' AND ns1.nspname = @s AND cl1.relname = @t
            ORDER BY con.conname, k.ord
            """))
        {
            AddParam(cmd, "@s", obj.Schema);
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
                        ReferencedSchema = Text(reader, "ref_schema") ?? string.Empty,
                        ReferencedTable = Text(reader, "ref_table") ?? string.Empty,
                    };
                    currentName = name;
                    details.ForeignKeys.Add(current);
                }

                current.Columns.Add(reader.GetString(3));
                current.ReferencedColumns.Add(reader.GetString(4));
            }
        }

        return details;
    }
}

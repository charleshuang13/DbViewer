namespace DbViewer.Core;

public sealed class DbObjectInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsView { get; init; }

    public string DisplayName => string.IsNullOrEmpty(Schema) ? Name : Schema + "." + Name;

    public string QualifiedName(DbProvider provider) => provider.Qualify(Schema, Name);

    public override string ToString() => DisplayName;
}

public sealed class ColumnInfo
{
    public string Name { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public bool IsNullable { get; set; } = true;
    public bool IsPrimaryKey { get; set; }
    public int Ordinal { get; set; }
    public string? DefaultValue { get; set; }

    /// <summary>
    /// v4.42.5：计算列 / 生成列 / rowversion —— 不能出现在 INSERT/UPDATE 的列清单里，
    /// 否则整条语句报错（SQL Server "Cannot update a timestamp column"、PG "cannot insert into generated column"）。
    /// </summary>
    public bool IsComputed { get; set; }

    public bool IsBinary =>
        DataType.Contains("blob", StringComparison.OrdinalIgnoreCase) ||
        DataType.Contains("binary", StringComparison.OrdinalIgnoreCase) ||
        DataType.Contains("bytea", StringComparison.OrdinalIgnoreCase) ||
        DataType.Contains("image", StringComparison.OrdinalIgnoreCase);

    public string TypeSummary =>
        DataType + (IsPrimaryKey ? " · PK" : string.Empty) + (IsNullable ? " · NULL" : " · NOT NULL");

    public override string ToString() => $"{Name}  ({TypeSummary})";
}

public sealed class IndexInfo
{
    public string Name { get; set; } = string.Empty;
    public bool IsUnique { get; set; }
    public bool IsPrimary { get; set; }
    public List<string> Columns { get; } = new();

    public override string ToString() =>
        $"{Name} ({(IsPrimary ? "PK" : IsUnique ? "UNIQUE" : "INDEX")}): {string.Join(", ", Columns)}";
}

public sealed class ForeignKeyInfo
{
    public string Name { get; set; } = string.Empty;
    public string ReferencedSchema { get; set; } = string.Empty;
    public string ReferencedTable { get; set; } = string.Empty;
    public List<string> Columns { get; } = new();
    public List<string> ReferencedColumns { get; } = new();

    public override string ToString() =>
        $"{Name}: ({string.Join(", ", Columns)}) → {ReferencedTable}({string.Join(", ", ReferencedColumns)})";
}

public sealed class TableDetails
{
    public TableDetails(DbObjectInfo obj) => Object = obj;

    public DbObjectInfo Object { get; }
    public List<ColumnInfo> Columns { get; } = new();
    public List<IndexInfo> Indexes { get; } = new();
    public List<ForeignKeyInfo> ForeignKeys { get; } = new();

    public List<ColumnInfo> PrimaryKeyColumns =>
        Columns.Where(c => c.IsPrimaryKey).OrderBy(c => c.Ordinal).ToList();

    public bool IsEditable => !Object.IsView && PrimaryKeyColumns.Count > 0;
}
